# Model configuration

How a class maps to a table is described in two places, merged into one description per database:

1. **Attributes** on the class: `[Table]`, `[Column]`, `[ForeignKey]`, `[Ignore]`
   ([Entities and attributes](entities-and-attributes.md)).
2. **Code**, per database: `Entity<T>` on the builder `AddSqlServerDatabase` and its siblings return.
   For a class that cannot carry the cl2j attributes (a domain project, another library), or to change
   what its attributes say on one database.

Rules for every class of a database are [conventions](#conventions).

**Precedence, setting by setting: code, then the attribute, then the default.** A setting the code
leaves out keeps the attribute's; a setting neither gives keeps the default. A type configured nowhere
in code is described exactly as before.

The types live in `cl2j.Database.Configuration`.

## A class without attributes

<!-- compiled: ModelConfiguration1 -->
```cs
public sealed class PlainItem
{
    public Guid Id { get; set; }

    public string Label { get; set; } = string.Empty;

    public List<string> Tags { get; set; } = [];

    // Get-only: a read could not fill it, so it must not be a column.
    public int TagCount => Tags.Count;
}
```

<!-- compiled: ModelConfiguration2 -->
```cs
services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
    .Entity<PlainItem>(e =>
    {
        e.Table("PlainItems");
        e.Key(o => o.Id).Generated(new GuidV7KeyGenerator());
        e.Column(o => o.Label).Length(50).Required();
        e.Column(o => o.Tags).Json();
        e.Ignore(o => o.TagCount);
    });
await using var provider = services.BuildServiceProvider();

var items = provider.GetRequiredService<IDatabase>().Table<PlainItem>();
await items.CreateTableIfRequired();
var item = new PlainItem { Label = "first", Tags = ["a", "b"] };
await items.Insert(item);                                   // item.Id is a version 7 Guid
var again = await items.QueryKey(item.Id);                  // the list is read back too
```

`CreateTable` makes `PlainItems` with `Id`, `Label` (length 50, `NOT NULL`) and `Tags` (JSON);
`Insert` sets a version 7 `Guid` key; `QueryKey` reads the row back, the list included.

Proven by `EntityConfigurationTestsBase.A_class_without_attributes_is_created_inserted_and_read_through_code_configuration`
(SQL Server, MySQL and PostgreSQL).

## What can be set

| On `EntityBuilder<T>` | Effect |
|---|---|
| `Table(name, schema = null)` | The table on this database, in place of `[Table]` or the class name. A table given without a schema has none: the schema of `[Table]` is not kept. |
| `Key(x => x.P)` | `P` is a key, and a column even under `[Ignore]`. Returns a `KeyBuilder` ([Keys](#keys)). |
| `Column(x => x.P)` | `P` is a column, even under `[Ignore]`. Returns a `ColumnBuilder`. |
| `Ignore(x => x.P)` | `P` is not a column, even with a `[Column]`. |

| On `ColumnBuilder<T>` | Replaces |
|---|---|
| `Name(name)` | `[Column(Name = ...)]`, else the property name |
| `TypeName(typeName)` | `[Column(TypeName = ...)]` |
| `Length(length)` | `[Column(Length = ...)]`; `0` for none |
| `Decimals(decimals)` | `[Column(Decimals = ...)]` |
| `Required(bool = true)` | `[Column(Required = ...)]`; `Required(false)` allows `NULL` where the attribute refuses it |
| `Json(bool = true)` | `[Column(Json = ...)]`; `Json(false)` stores the property as itself where the attribute says JSON |
| `Default(sql)` | `[Column(Default = ...)]` |
| `ForeignKey(name, referenceTable, referenceField, referenceSchema = null)` | `[ForeignKey]` |

Every setting of a column, on a property that has none of them:

<!-- compiled: ModelConfiguration3 -->
```cs
public sealed class PlainOrder
{
    public Guid Id { get; set; }

    public string Label { get; set; } = string.Empty;

    public string? Note { get; set; }
}
```

<!-- compiled: ModelConfiguration4 -->
```cs
services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
    .Entity<PlainOrder>(e => e.Column(o => o.Note)
        .Name("Remark")
        .TypeName("nvarchar(33)")
        .Length(33)
        .Decimals(2)
        .Required()
        .Json()
        .Default("'none'")
        .ForeignKey("FK_Remarks", "Remarks", "Code", "ref"));
```

Proven by `EntityConfigurationTests.Each_setting_of_a_column_reaches_the_descriptor`, and per member of
the attribute by `EntityConfigurationTests.Code_wins_over_each_member_of_the_attribute` (`Required` and
`Json` both ways). Length and decimals reach `CREATE TABLE` (`decimal(10,3)`, `nvarchar(200)` for a JSON
column): `EntityConfigurationTests.The_length_and_decimals_given_in_code_reach_create_table_for_a_decimal_and_a_json_column`.

## Overriding an attribute

<!-- compiled: ModelConfiguration5 -->
```cs
[Table("Overridden")]
public sealed class OverriddenRow
{
    [Column(IsKey = true, Length = 20)]
    public string Code { get; set; } = string.Empty;

    [Column(Name = "OldCaption", Length = 10)]
    public string Caption { get; set; } = string.Empty;
}
```

<!-- compiled: ModelConfiguration6 -->
```cs
services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
    .Entity<OverriddenRow>(e => e.Column(o => o.Caption).Name("Caption").Length(60));
```

The table has a `Caption` column of length 60 and no `OldCaption`; `Code` keeps its attribute, key
included. Proven by `EntityConfigurationTestsBase.Code_configuration_overrides_an_attribute_on_the_same_column`
(every provider) and `EntityConfigurationTests.A_setting_the_code_leaves_out_keeps_the_attribute_and_an_unconfigured_type_is_unchanged`.

**Code overrides, it does not clear.** `TypeName`, `Default` and the names of `ForeignKey` refuse a blank
value, so a `TypeName`, a `Default` or a `[ForeignKey]` the attribute gives can be replaced from code,
not removed. A key generator given in code cannot be taken back by a later call either, only replaced
by another one. `Length(0)`, `Required(false)` and `Json(false)` do turn their setting off, and a key
source given in code replaces the attribute's whole key declaration ([Keys](#keys)).

## Including and leaving out properties

<!-- compiled: ModelConfiguration7 -->
```cs
public sealed class AttributedRow
{
    public int Id { get; set; }

    [Ignore]
    public string Hidden { get; set; } = string.Empty;

    [Column(Length = 20)]
    public string Visible { get; set; } = string.Empty;
}
```

<!-- compiled: ModelConfiguration8 -->
```cs
services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
    .Entity<AttributedRow>(e =>
    {
        e.Column(o => o.Hidden);
        e.Ignore(o => o.Visible);
    });
```

`Hidden` carries `[Ignore]` and becomes a column; `Visible` carries `[Column]` and is left out.
Inclusion is a setting like the others: `Column` and `Key` include, `Ignore` excludes, and the last call
wins, so `Ignore` after `Key` drops the column and its key.

Proven by `EntityConfigurationTests.Column_includes_a_property_the_attribute_ignores_and_Ignore_excludes_one_it_maps`.

## Several calls

Several `Entity<T>` calls for the same type and database add up, and the last one wins for a setting:

<!-- compiled: ModelConfiguration9 -->
```cs
services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
    .Entity<PlainOrder>(e =>
    {
        e.Column(o => o.Note).Length(10).Required();
        e.Ignore(o => o.Label);
    })
    .Entity<PlainOrder>(e =>
    {
        e.Column(o => o.Note).Length(20);
        e.Column(o => o.Label);
    });
// Note: Length 20, still Required; Label is a column again.
```

Proven by `EntityConfigurationTests.Several_Entity_calls_accumulate_and_the_last_call_wins_for_one_setting`.

## Keys

`Key(x => x.P)` makes `P` a key. What [Keys](keys.md) says about sources, generators and defaults
applies unchanged; the code only declares it.

| `KeyBuilder` call | The same as |
|---|---|
| (none) | The attribute's key declaration, else the default of the type: the server for a single `int`, `long` or `Guid`, the caller for any other |
| `FromServer()` | `[Column(KeySource = KeySource.Server)]` |
| `FromCaller()` | `[Column(KeySource = KeySource.Caller)]` |
| `Generated(instance)` | `[Column(KeyGenerator = ...)]`, with this instance |
| `Generated<TGenerator>()` | `[Column(KeyGenerator = typeof(TGenerator))]` |
| `FromCaller().Generated(g)` | `[Column(KeySource = KeySource.Caller, KeyGenerator = ...)]`: the caller supplies the key, and `g` only serves `NewKey` |

<!-- compiled: ModelConfiguration10 -->
```cs
public sealed class NumberedRow
{
    public int Number { get; set; }

    [Column(Length = 20)]
    public string Label { get; set; } = string.Empty;
}
```

<!-- compiled: ModelConfiguration11 -->
```cs
var generator = new GuidV7KeyGenerator();

services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
    .Entity<NumberedRow>(e => e.Key(o => o.Number).FromServer());
services.AddSqlServerDatabase("caller", o => o.ConnectionString = connectionString)
    .Entity<NumberedRow>(e => e.Key(o => o.Number).FromCaller());
services.AddSqlServerDatabase("generated", o => o.ConnectionString = connectionString)
    .Entity<PlainOrder>(e => e.Key(o => o.Id).Generated(generator));
services.AddSqlServerDatabase("callerWithGenerator", o => o.ConnectionString = connectionString)
    .Entity<PlainOrder>(e => e.Key(o => o.Id).FromCaller().Generated(generator));
```

Proven by `EntityConfigurationTests.Each_source_of_a_key_given_in_code_reaches_the_descriptor`.

- **Several `Key` calls make a composite key**, its columns in the order the properties are declared
  in the class, not the order of the calls (`Key(o => o.Note); Key(o => o.Label);` gives `Label, Note`
  when `Label` is declared first). Every part without a source is supplied by the caller
  (`EntityConfigurationTests.Several_Key_calls_make_a_composite_key_in_the_order_the_properties_are_declared`).
- **Keys declared in code add to the keys the attributes declare**
  (`EntityConfigurationTests.A_key_given_in_code_joins_the_keys_the_attributes_declare`). The `Id`
  convention applies only when neither declares a key
  (`EntityConfigurationTests.Without_a_key_in_code_or_in_the_attributes_the_Id_convention_applies`).
- **A key source given in code replaces the attribute's whole key declaration**: `IsKey`, `KeySource` and
  `KeyGenerator`. On a property declared `[Column(KeyGenerator = typeof(OrderKeys), Length = 40)]`,
  `Key(o => o.Id).FromCaller()` gives a caller key with no generator, with its `Length` kept.
  `Key(o => o.Id)` with no source call keeps the attribute's declaration
  (`EntityConfigurationTests.A_key_source_given_in_code_replaces_the_declaration_of_the_property`,
  `EntityConfigurationTests.A_key_given_in_code_without_a_source_keeps_the_declaration_of_the_attribute`).
- **The source and the generator are two settings**, each won by the last call. `FromServer()` with a
  generator, or on a key that is not a single `int`, `long` or `Guid`, fails as its attribute does, when
  the model is checked (`EntityConfigurationTests.A_server_key_with_a_generator_fails_as_its_attribute_does`,
  `EntityConfigurationTests.FromServer_on_a_string_key_fails_when_the_database_is_created`).

### Key generators from the container

`Generated<TGenerator>()` is the way to take a key generator from the container. It takes the generator
registered in the service provider of the database, else makes one with the services of the database
(`ActivatorUtilities`), so its constructor can take them. It does so once, when the database is
created, and the database keeps that instance. A generator an attribute names
(`[Column(KeyGenerator = typeof(X))]`) is never taken from the container: it is made with its
parameterless constructor.

<!-- compiled: ModelConfiguration12 -->
```cs
/// <summary>A service the container holds, which <see cref="SeededGenerator"/> needs.</summary>
public sealed record Seed(long Value);

/// <summary>Not registered itself: made from the container, which holds its seed.</summary>
public sealed class SeededGenerator(Seed seed) : KeyGenerator<long>
{
    private long last = seed.Value;

    public override long NewKey(ColumnDescriptor column) => Interlocked.Increment(ref last);
}

public sealed class LongKeyed
{
    public long Id { get; set; }

    [Column(Length = 20)]
    public string Label { get; set; } = string.Empty;
}
```

<!-- compiled: ModelConfiguration13 -->
```cs
services.AddSingleton(new Seed(40));
services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
    .Entity<LongKeyed>(e => e.Key(o => o.Id).Generated<SeededGenerator>());
```

Proven by `EntityConfigurationTests.A_generator_type_that_is_not_registered_is_made_with_the_services_of_the_database`
and `EntityConfigurationTests.A_generator_type_is_taken_from_the_service_provider_of_the_database_when_registered_there`.
When the services cannot make it, the model is invalid, naming the property and the generator
(`EntityConfigurationTests.A_generator_type_that_cannot_be_made_fails_when_the_database_is_created`).

A generator type named with `Generated<TGenerator>()` is resolved **once per database**, when the
database is created, however many entities name it, and that instance is then used after the provider
is disposed (`KeyGeneratorInstanceTests.A_generator_type_named_in_code_is_one_instance_for_every_entity_and_insert_of_a_database`,
`KeyGeneratorInstanceTests.A_registered_generator_type_named_in_code_is_resolved_once_when_the_database_is_created_and_kept`).
It serves every operation on those entities there, from several threads at once: **it must be
thread-safe**. Its constructor must not read the `DatabaseOptions` of its own database: it is made while
those options are validated at start, and reading them there re-enters that validation. A generator
an attribute names is made with its parameterless constructor, once per database and generator type
([Keys](keys.md#a-generator-of-your-own)).

## Per database

A configuration belongs to the database whose builder it is called on, by name. Another database keeps
its own configuration, or none:

<!-- compiled: ModelConfiguration14 -->
```cs
services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
    .Entity<PlainOrder>(e => e.Column(o => o.Note).Name("DefaultNote"));
services.AddSqlServerDatabase("europe", o => o.ConnectionString = connectionString)
    .Entity<PlainOrder>(e => e.Column(o => o.Note).Name("EuropeNote"));
services.AddSqlServerDatabase("plain", o => o.ConnectionString = connectionString);
```

The column of `Note` is `DefaultNote` on the default database, `EuropeNote` on `europe` and `Note` on
`plain`. Proven by `EntityConfigurationTests.Each_database_keeps_its_own_configuration`; on a real server,
two databases map one class to two tables, one of them renaming a column, by
`EntityConfigurationTestsBase.Two_databases_on_one_server_map_one_type_to_two_tables` (every provider).

The configuration applies to `T` itself: a class that derives from it is described by its own
attributes.

### The table, `MapTable` and views

The table of a type on a database is, from the most specific: the name of a
[table view](extending.md#another-table), then `MapTable<T>` or `Entity<T>().Table(...)`, then
`[Table]`, then the class name.

`MapTable<T>` and `Entity<T>().Table(...)` **are never both given for one type and database**: the model
is invalid, and the failure names the type and `MapTable`
(`EntityConfigurationTests.MapTable_and_a_table_given_in_code_for_the_same_type_fail_when_the_database_is_created`).
`MapTable` beside a configuration that names no table is kept
(`EntityConfigurationTests.MapTable_beside_a_configuration_that_names_no_table_is_kept`).

### Foreign key names

A table given in code is another table than the one `[Table]` declares, as a mapped table is. So the
name of a `[ForeignKey]` attribute is digested there, as with `MapTable`: `<name>_<digest>`, the declared
name (cut, whole characters only, so that the whole fits 63 bytes) and 16 hexadecimal digits of a
SHA-256 of that name and the table's, so `FK_Attr` becomes `FK_Attr_` and 16 digits. Two
databases on one server can each create a table from the type, and their constraint names do not clash.
A foreign key **named in code** is used as given in the table of its database, and digested only in a
view of another table.

Proven by `EntityConfigurationTests.A_table_given_in_code_wins_over_the_attribute_and_digests_the_name_of_an_attribute_foreign_key`,
`EntityConfigurationTests.A_foreign_key_named_in_code_is_used_as_given_in_the_table_of_its_database_and_digested_in_a_view_of_another`
and, on a real server, `EntityConfigurationTestsBase.Two_databases_on_one_server_map_a_type_with_a_foreign_key_to_two_tables`
(every provider).

## When the model is checked

- **At the call.** `configure` runs immediately. An expression that is not a direct access to a public
  readable property of `T` (`o => o.Label.Length`, a field, a method, a static property) throws an
  `ArgumentException`. So does a blank `Name`, `TypeName`, `Default`, foreign-key name or schema; a
  negative `Length` or `Decimals` throws an `ArgumentOutOfRangeException`, and a null builder, action
  or generator an `ArgumentNullException`
  (`EntityConfigurationTests.An_expression_that_is_not_a_direct_access_to_a_public_readable_property_throws_at_the_call`,
  `EntityConfigurationTests.An_invalid_column_setting_throws_at_the_call`,
  `EntityConfigurationTests.The_other_invalid_arguments_throw_at_the_call`).
- **At host start.** Everything else: a key source the type cannot serve, a generator that cannot be
  made or does not fit the key, a table named twice. `Entity<T>` adds the model to the validation of the
  database's `DatabaseOptions`, which runs when the host starts. An invalid model stops the host with an
  `OptionsValidationException`, beside any invalid option. Its failures name the type, and the property
  when a column or a key is invalid; a table named twice names the type only.

  <!-- compiled: ModelConfiguration15 -->
  ```cs
  services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
      .Entity<PlainOrder>(e => e.Key(o => o.Label).FromServer());      // a string key cannot come from the server

  await using var provider = services.BuildServiceProvider();
  try
  {
      provider.GetRequiredService<IDatabase>();
  }
  catch (OptionsValidationException exception)
  {
      Console.WriteLine(exception.Failures.First());                   // names PlainOrder.Label
  }
  ```

  Proven by `EntityConfigurationTests.An_invalid_model_stops_the_host_at_start_with_the_validation_of_the_options`,
  `EntityConfigurationTests.An_invalid_model_of_a_named_database_and_a_table_named_twice_stop_the_host_at_start`
  and `EntityConfigurationTests.A_valid_model_lets_the_host_start_and_each_database_checks_only_its_own`.
- **Without a host**, the same validation runs when the `IDatabase` of the database or its options are
  first resolved, with the same `OptionsValidationException`. Resolving the `ICommandBuilder` itself
  throws the `DatabaseException` (or, for a table named twice, the `InvalidOperationException`) directly.
- Each database checks only its own model. A database with no `Entity<T>` call has nothing more checked
  at start than before.

`Entity<T>` needs a command builder that derives from `RelationalCommandBuilder`, as those of the three
provider packages do; another one fails with a `DatabaseException` about the entity configuration
(`EntityConfigurationTests.A_configuration_needs_a_command_builder_that_can_serve_it`).

## What a type hook sees

A [type mapper](extending.md#extend-the-type-mapping) or a provider reads a column's settings from
the `ColumnDescriptor`: `column.Length`, `column.Decimals`, `column.Required`, `column.Json`,
`column.TypeName`, `column.Default`. These are the resolved settings, code included. A hook that reads
`column.ColumnAttribute` still sees the settings given in code: for a column configured in
code that attribute is a merged copy, and the attribute on the property is not changed. A column the code
does not configure keeps the attribute of its property.

Proven by `EntityConfigurationTests.A_type_hook_that_reads_the_attribute_of_a_column_sees_the_settings_given_in_code`,
`EntityConfigurationTests.A_configured_column_carries_a_copy_and_the_shared_default_of_another_type_is_untouched`,
`EntityConfigurationTests.Two_databases_configuring_one_type_differently_each_see_their_own_attribute`
and `EntityConfigurationTests.A_column_the_code_does_not_configure_carries_the_attribute_of_its_property_itself`.

## Performance

The description of a type is built once per database (for a type configured in code, when the model is
checked); the configuration costs nothing per query or per row.

Reading rows is where code configuration can cost something. The [generated reader](row-reader.md) of a
type follows its attributes, as the source generator saw them at build time. A type whose code
configuration changes a column's name, `Json`, `Required` or key strictness reads through the
[run-time reader](row-reader.md#the-run-time-reader): at parity from 100 rows, at most about 25 ns
slower per call at one row (6.7.0 benchmarks,
[`benchmarks/README.md`](../../benchmarks/README.md#generated-reader-against-run-time-reader-steady-state)).
Key strictness: a key without a generator is read as a required value, a key with one as an optional
one, so making a column a key or giving a key a generator changes it. Including or leaving out a
column does too. A table name, a length, a type name, a default or a foreign key does not: such a type
keeps its generated reader.

A type configured in code keeps its own reader per database, so two databases that map one type
differently never share a reader.

Proven by `EntityConfigurationTests.A_type_whose_reads_the_code_does_not_change_keeps_its_generated_reader`,
`EntityConfigurationTests.A_type_whose_json_setting_is_changed_in_code_is_read_by_the_run_time_reader`,
`EntityConfigurationTests.A_type_whose_column_name_is_changed_in_code_is_read_by_the_run_time_reader` and
`EntityConfigurationTests.Two_databases_read_one_type_each_through_its_own_mapping`.

## Conventions

Rules that apply to every class of one database, so that a model with a consistent naming scheme or
key rule needs no attribute and no `Entity<T>` per class.

<!-- compiled: ModelConfiguration16 -->
```cs
public class CustomerOrder
{
    public int Code { get; set; }

    public string CustomerName { get; set; } = string.Empty;

    public string? DeliveryNote { get; set; }
}
```

<!-- compiled: ModelConfiguration17 -->
```cs
services.AddPostgreSqlDatabase(o => o.ConnectionString = connectionString)
    .Conventions(c => c
        .TableName(type => NamingConventions.SnakeCase(type.Name))
        .ColumnName(property => NamingConventions.SnakeCase(property.Name))
        .Key(property => property.Name == "Code")
        .DefaultStringLength(80));
```

`CreateTable` makes `customer_order` with `code` (the key, generated by the server), `customer_name`
and `delivery_note` (both of length 80).

| On `ConventionsBuilder` | Applies to |
|---|---|
| `TableName(type => ...)` | A type that neither `MapTable`, `Entity<T>().Table` nor a `[Table]` with a name names. The table is in the default schema. |
| `ColumnName(property => ...)` | A property that neither `Entity<T>().Column(...).Name` nor `[Column(Name)]` names. |
| `Key(property => ...)` | A type that declares no key, in code or by attribute: the mapped properties matched make the key, composite when there are several, in declaration order, each with the default source of its type. It replaces the rule on `Id`. |
| `DefaultStringLength(length)` | A column stored as a `string` that declares no length, is not JSON and names no `TypeName`. `Length(0)` in code declares "none", and stays. |

`NamingConventions.SnakeCase` gives `customer_id` for `CustomerId`, `http_server` for `HTTPServer` and
`address2_line` for `Address2Line`. A rule can be any function of the type or the property.

**Precedence, most specific wins: code (`Entity<T>`, `MapTable`), then attributes, then conventions,
then defaults.** Several `Conventions` calls for one database add up, and the last one wins for a
setting.

- **Names.** A name a rule gives behaves as the same name given by `[Table]` or `[Column(Name)]` in
  everything the library writes and reads: statements and their parameters, reads, bulk insert, DDL, and
  `column.ColumnAttribute` in a type hook. A class that raw SQL rows are read into follows the column
  rule too: name the columns of the result as the rule names them. The table and key rules are not asked
  about an anonymous filter object. The column name `UpdateColumn` takes is the one the column has, as with
  `[Column(Name)]`.
- **Every class described on the database**, a class raw SQL rows are read into included: a key rule that
  matches its properties makes them its key, which is read without a NULL check.
- **Raw SQL parameters are the exception.** A rule never renames a parameter of SQL you write:
  `new { CustomerName }` is bound as `@CustomerName` whatever the column is called. A `[Column(Name)]`
  or an `Entity<T>` name still wins, as without conventions. A filter the library writes, such as
  `QuerySingle<T>(object)` or `QueryStream`, uses the column names.
- **The `Id` rule** compares the name before any convention, so a naming rule that makes `Id` into
  `id` keeps the key. A database with a `Key` rule does not apply the `Id` rule.
- **Foreign keys.** The table a rule names is the type's own table on that database. The table, column
  and constraint names a `[ForeignKey]` gives are written as given: no rule touches them.
- **Errors.** A rule that returns null or a blank name, or throws, gives a `DatabaseException` naming
  the type, and the property for a column or a key, with the rule's own exception inside. A type
  configured with `Entity<T>` is checked when the host starts; any other when it is first described on
  the database.

A database with no convention behaves as before, and no rule of one database reaches another.

**Performance.** Conventions are applied once, when the description of a type is built. A type whose
column names a rule changes is read on that database by the
[run-time reader](row-reader.md#the-run-time-reader), and so is one the key rule gives other keys than
the `Id` rule would when that changes which columns are read without a NULL check: at parity from 100
rows, at most about 25 ns slower per call at one row (6.7.0 benchmarks,
[`benchmarks/README.md`](../../benchmarks/README.md#generated-reader-against-run-time-reader-steady-state)).
A rule that changes only table names or lengths costs nothing per read, and neither does a key rule
that gives the keys the `Id` rule would.

Proven by `ConventionsTests`, `NamingConventionsTests`, `ConventionsTestsBase` (SQL Server, MySQL and
PostgreSQL) and `DocumentationSamplesTests.The_conventions_of_the_model_configuration_page_name_the_table_and_its_columns`.
