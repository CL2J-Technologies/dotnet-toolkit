# How rows are read

Every query turns rows into objects with a **row reader**, one per entity type, cached for the life of
the process (an entity with [type handlers](type-handlers.md) gets one per database, since each database
has its own handlers, registered or given by a [type mapper](extending.md#extend-the-type-mapping); so
does an entity [configured in code](model-configuration.md), since each database has its own
configuration). Since 6.7.0 that reader is written **at build time** by a C# source generator that ships
inside the `cl2j.Database` package. Nothing is compiled at run time, and the application deploys no
compiler.

## The generated reader

Referencing the `cl2j.Database` package adds its source generator to the project (it sits in the
package's `analyzers/dotnet/cs` folder; there is nothing to configure). On every build it writes a
reader for each entity the project declares:

- a class or struct with `[Table]`;
- a class or struct with at least one `[Column]` property;
- a class or struct passed explicitly as a type argument to a generic method of `cl2j.Database`, such
  as `database.Query<Summary>(sql)`, even without an attribute.

Each reader is plain C# in the `cl2j.Database.Generated` namespace, with the same getters and
conversions described in [Type mapping](type-mapping.md). It registers itself when the assembly loads,
and `cl2j.Database` uses it on the first read of the type. To see the code, set
`<EmitCompilerGeneratedFiles>true</EmitCompilerGeneratedFiles>` in the project and look under
`obj/.../generated/cl2j.Database.Generators/`, or expand **Dependencies › Analyzers** in the IDE. It
can be stepped through in the debugger like any other source.

Before it uses a generated reader, `cl2j.Database` compares the mapping the generator saw (property,
column name, and whether the column is a key, required or JSON) with the one it reads from the type at
run time. They differ when the entity assembly was built against another version of the mapping
rules, or when a [configuration in code](model-configuration.md) or a
[convention](model-configuration.md#conventions) changes what a read maps; then the
generated reader is ignored and the run-time one below is used.

A type whose code configuration changes a column's name, `Json`, `Required` or key strictness (whether
a column is a key, and whether that key has a generator), or the set of its columns, reads through the
run-time reader: at parity from 100 rows, at most about 25 ns slower per call at one row (6.7.0
benchmarks, [`benchmarks/README.md`](../../benchmarks/README.md#generated-reader-against-run-time-reader-steady-state)).
A configuration that only changes the table, a length, a column type, a default or a foreign key keeps
the generated reader. The decision is made per database: a type configured in code keeps its own reader
on each database, so a database that maps it differently is never handed another one's reader
(`EntityConfigurationTests.Two_databases_read_one_type_each_through_its_own_mapping`).

A property of a type the library does not map is read through the database's
[type handler](type-handlers.md) when it has one, and cast from what the provider returns when it has
none. The generated reader does this too, so such an entity keeps its generated reader. The exception is
an **enum or a built-in type with a handler**: the generator has already chosen how to read those, so
that entity uses the run-time reader. A type mapper that only names column types changes nothing here.

## The run-time reader

A type the generator does not see still reads. `cl2j.Database` then builds the reader from the type's
description: an expression tree, compiled once per type by the .NET runtime, with no compiler package
involved. It reads exactly like a generated one: the same typed getters for key and required columns,
the same `NULL` handling for optional ones, the same conversions. A test suite reads the same rows
through both readers, without a server and on each of the three providers, and requires identical
entities or identical exceptions.

The generator leaves a type to the run-time reader when:

- it is declared in an assembly built without the generator (an entity library that references
  `cl2j.Database` through a project reference rather than the package, or an older package version);
- it is generic, nested in a generic type, nested `private` or `protected`, or `file`-local;
- it is only known at run time (`Type` built by reflection, or a type parameter `T`);
- it has something the generator cannot reproduce with certainty: no accessible parameterless
  constructor, an abstract class, a property hidden with `new`, an indexer, a static property, a class
  derived from `ColumnAttribute`, a `required` member it would not set, a member marked
  `[Obsolete(..., true)]`.

In the last group, the run-time reader reports the problem the same way it always did (see
[Errors and diagnostics](errors-and-diagnostics.md)), or reads the type if the rules allow it.

The first read of a type served by the run-time reader costs a few milliseconds to build it (about 6 ms
more than the generated one in the [cold start measure](../../benchmarks/README.md#70-against-670-default-job-two-passes-of-each), 7.0: 23.5 ms
against 17.5 ms for the whole first call). In steady state the
[measurement](../../benchmarks/README.md#generated-reader-against-run-time-reader-steady-state) shows the same
speed and the same allocations from 100 rows up, and at one row a difference of at most about 25 ns per
call, which one pair of runs does not establish.

## Turning the generated readers off

<!-- compiled: RowReader1, not run: it switches the generated readers off for the whole process, which the other tests of this suite rely on -->
```cs
AppContext.SetSwitch(cl2j.Database.Helpers.DbReaderExtensions.DisableGeneratedReadersSwitch, true);
```

Set before the first read, this makes every type use the run-time reader. It is a safety valve, not a
setting to tune: the two readers behave the same.

## Reading a `DbDataReader` yourself

`DbReaderExtensions.GetRowReader<T>(tableDescriptor)` returns the cached reader, for code that walks a
reader on its own (several result sets, a stream of your own; for the common case see
`QueryStream<T>` in [Queries](queries.md#streaming)):

<!-- compiled: RowReader2 -->
```cs
[Table("Product")]
public class Product
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;
}

public static class ProductRows
{
    public static async IAsyncEnumerable<Product> Read(DbCommand command, ICommandBuilder commandBuilder)
    {
        var descriptor = TableDescriptorFactory.Create(typeof(Product), commandBuilder.DatabaseFormatter);
        var rowReader = DbReaderExtensions.GetRowReader<Product>(descriptor);

        await using var reader = await command.ExecuteReaderAsync();
        var ordinals = rowReader.GetOrdinals(reader); // once per result set; throws if a column is missing
        while (await reader.ReadAsync())
            yield return rowReader.Read(reader, ordinals);
    }
}
```

`IsGenerated` says which reader you got.

## Native AOT and trimming

What changed in 6.7.0, and what did not:

- **No compiler at run time.** Before 6.7.0 the first read of each type compiled C# with Roslyn
  (`Microsoft.CodeAnalysis.CSharp`, through `cl2j.Scripting`), which Native AOT cannot do at all and
  which put about 17 MB of compiler assemblies in every deployment. Both are gone.
- **The generated reader is AOT- and trim-friendly code**: direct property setters and typed getters,
  no reflection, no dynamic code. A JSON column goes through `System.Text.Json`'s reflection-based
  serializer, which is not.
- **The rest of the library still uses reflection** on the entity: the table description
  (`Type.GetProperties()` and the attributes), parameter binding on writes, and the run-time reader
  (an expression tree, which Native AOT interprets rather than compiles). `cl2j.Database` is therefore
  not annotated as trim- or AOT-compatible, and the trimmer will report it. An AOT application has to
  keep the entity types' public properties (for example with `[DynamicallyAccessedMembers]` on a
  root, or a `TrimmerRootDescriptor`) and should test its reads. Making the whole library AOT-safe is a
  separate piece of work.
- **Checked for 6.7.0:** a trimmed, self-contained publish (`PublishTrimmed`, linux-x64) of a console
  application reads from SQL Server through the generated reader, with no compiler loaded. The
  trimmer's warnings for `cl2j.Database` are the reflection listed above. Native AOT itself was not
  part of that check.

## Before 6.7.0

The reader was generated as C# text and compiled with Roslyn on the first read of each type. That cost
close to a second on the first read of each type, required `Microsoft.CodeAnalysis.CSharp` to be
deployed with the application, and failed only at that first read when it was missing (#42). An
entity also had to be `public`, because the compiled reader lived in an assembly of its own; it may now
be `internal`.

`cl2j.Database` no longer references `cl2j.Scripting`. An application that used `cl2j.Scripting`
without referencing it itself, through `cl2j.Database`, now has to add the package reference.
