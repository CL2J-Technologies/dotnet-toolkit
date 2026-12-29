# Implementing a cl2j.Database provider

A provider teaches `cl2j.Database` one database engine: how to quote names, which column type
each CLR type gets, how the server hands back a generated key, and how to bulk-load rows. Everything else — the statements, the parameter binding, the generated reader — is shared,
and a provider is a short subclass of `RelationalCommandBuilder` plus a test fixture.

There are two ways to write one. For a related engine, one that speaks nearly the same SQL as SQL Server,
MySQL or PostgreSQL through the same driver, [derive that provider](#a-related-engine-derive-a-provider) and
override what differs. For another engine, [subclass `RelationalCommandBuilder`](#1-what-the-core-already-does).

`cl2j.Database.SqlServer` is the reference implementation. The values quoted below for MySQL and
PostgreSQL come from the two spikes that preceded the providers; check them against the server.

A minimal provider that runs, and the lighter ways to extend an existing one, are in
[Extending cl2j.Database](../extending.md#another-database-engine).

## A related engine: derive a provider

`SqlServerCommandBuilder`, `MySqlCommandBuilder` and `PostgreSqlCommandBuilder` are public, not sealed, and
have a public parameterless constructor. A provider for a related
engine is a class that derives from one of them, in an assembly of its own, and overrides only what differs.
This one is
[`DerivedMySqlCommandBuilder`](../../cl2j.Database.Testing.DerivedMySql/DerivedMySqlCommandBuilder.cs), with
its comments shortened: one statement, one column type and one key rule.

<!-- compiled: ProvidersImplementingAProvider1 -->
```cs
using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Descriptors;
using cl2j.Database.MySql;

public class DerivedMySqlCommandBuilder : MySqlCommandBuilder
{
    public DerivedMySqlCommandBuilder()
    {
    }

    // A statement: name the storage engine, for a server whose default one has no transactions.
    public override TextStatement GetCreateTableStatement(TableDescriptor table)
    {
        var statement = base.GetCreateTableStatement(table);
        statement.Text += " ENGINE=InnoDB";
        return statement;
    }

    // A column type: what MariaDB makes of json, which has no JSON type of its own.
    protected override string GetJsonColumnType(ColumnAttribute attribute)
        => attribute.Length <= 0 ? "longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_bin" : base.GetJsonColumnType(attribute);

    // A key rule: the server numbers a short key too.
    protected override bool IsServerSuppliedType(Type storedType)
        => storedType == typeof(short) || base.IsServerSuppliedType(storedType);
}
```

`cl2j.Database.DerivedMySql.IntegrationTests` runs the MySQL integration suite with this builder in place of
the library's (the test files are linked, only the fixture is its own; one test that reads the length of every
column is excluded, and the project file says why). `DerivedMySqlOverridesTests` shows each override on the
server. The server is MySQL 8.4: the class was **not tested against MariaDB** or another engine.

### Registering it

Each `Add...Database` has an overload that takes a factory of your builder, with or without a name:

<!-- compiled: ProvidersImplementingAProvider2 -->
```cs
services.AddMySqlDatabase(o => o.ConnectionString = connectionString,
    _ => new DerivedMySqlCommandBuilder());

services.AddMySqlDatabase("reporting", o => o.ConnectionString = reportingConnectionString,
    _ => new DerivedMySqlCommandBuilder());
```

`AddSqlServerDatabase<TBuilder>` and `AddPostgreSqlDatabase<TBuilder>` do the same for their builders. The
type handlers, type mappers, table mappings and entity configurations of the database apply to your builder as
they do to the library's.

### What a related engine overrides

| What differs | Members |
|---|---|
| A statement | the overload that takes a `TableDescriptor` ([2.3](#23-changing-a-statement)) |
| Column types | `MapClrType`, `GetJsonColumnType`, `GetColumnDataType`, `CreateTypeMapper` |
| Keys | `IsServerSuppliedType`, `HasIdentityReadBack` ([key rules](../keys.md#key-rules-a-provider-can-change)); `GetIdentityRetrieval`, `IdentityKeyDeclaration`, `GuidKeyDeclaration`, `GetColumnKeyType` |
| Names | `QuoteIdentifier`, `FormatTableName`, `FormatColumnName`, `FormatParameterName`, `IsParameterName`, `ParameterNameComparer` |
| Where an unqualified table lives | `DefaultSchemaName`, `CurrentSchemaExpression` |
| Parameters | `PrepareParameter`, `MaxKeysPerStatement` |
| Bulk load | `WriteBulkAsync` ([the contract](#the-bulk-write-bulkwrite)); on MySQL also `InsertBatchRows` |
| The connection served | `Support` |

Call `base` for what does not differ. What is private in a provider builder is not part of the contract.

### What to watch for

- **The factory must return a new builder for each database.** A builder carries the table mappings, handlers,
  type mappers and entity configurations of one database. Create one builder per database, once: the descriptor
  cache keeps every builder instance alive for the life of the process. Sharing an instance is refused: when a
  factory returns the builder another database already uses, for example one registered in the container and
  returned twice, resolving that second database throws an `InvalidOperationException` that names both. The
  databases of two service collections are two databases; one service collection built twice is not
  (`SharedCommandBuilderTests`). A database with `Entity<T>` reports it as an `OptionsValidationException`, as
  it does the other failures of its configuration. A factory that returns `null` is a `DatabaseException`.
- **`MySqlCommandBuilder` has a namesake** in `MySqlConnector`. A file that imports both namespaces and names
  it needs an alias: `using MySqlCommandBuilder = cl2j.Database.MySql.MySqlCommandBuilder;`.
- **A connection you give to `database.Use(...)`** is checked by `Support` of the builder of that database, which
  a derived builder inherits from its base: a derived MySQL builder accepts the connections of the MySQL driver.
- **A SQL Server derivative that reads back a key that is not an integer, or an integer of another size,**
  overrides `GetIdentityRetrieval` too: the library's casts `SCOPE_IDENTITY()` to `bigint` for a `long` key and
  to `int` for any other.
- **A PostgreSQL derivative that changes how `COPY` writes a value** overrides `WriteBulkAsync` whole: the
  value writing is private.
- **`InsertBatchRows`** (1000 by default, at least 1) sizes the multi-row `INSERT` path of MySQL only, not
  `MySqlBulkCopy`. Lower it for a smaller `max_allowed_packet` or very wide rows.

## 1. What the core already does

| Concern | Where | Provider involvement |
|---|---|---|
| Every statement (create, drop, exists, insert, update, update column, delete, query, query by key, query by keys) | `RelationalCommandBuilder` | none, unless the engine needs different SQL (every statement is `virtual`, see 2.3) |
| Another table than the type's ([table views and `MapTable`](../extending.md#another-table)) | `RelationalCommandBuilder` | none: `QuoteIdentifier` and the table the statement methods are given are enough |
| Which columns an INSERT and a bulk insert leave out | keys whose `ColumnDescriptor.KeySource` is `Server` (by default a single int, long or Guid key, see [Keys](../keys.md)) | override `IsServerSuppliedType` to supply other types; the key DDL must make the server fill those in |
| Which key is read back | `HasIdentityReadBack` (by default a `Server` key that is neither a Guid nor a string) | supply the retrieval suffix, override the rule if needed |
| Parameter types and declarations | `ParameterDeclaration`, `ParameterTyping` | adjust per parameter in `PrepareParameter` |
| Enum parameters | bound as `Int32` (value and null) | none |
| `DateTime` parameters | bound as `DbType.DateTime2` unless the column declares another type | adjust in `PrepareParameter` if the driver needs it |
| Identity returned by `Insert<TOut>` | converted to `TOut` (`Convert.ChangeType`, invariant, overflow throws) | none: return the server's own type |
| Splitting `QueryKeys` into several statements | `QueryKeyBatches`, by `MaxKeysPerStatement` | override the batch size if the engine allows more parameters |
| Which handler converts a column, and its type | the provider's type mapper: the handlers of `AddTypeHandler`, then `MapClrType` | override `CreateTypeMapper` if the driver needs handlers of your own (section 4) |
| Reading rows | the generated reader, cached **per entity type, not per provider** (per database for an entity with [type handlers](../type-handlers.md) or [configured in code](../model-configuration.md)) | none (see section 4) |
| Bulk insert preamble (descriptor, columns, a reader over the items with their stored values, the timeout) | `RelationalCommandBuilder.BulkInsert` | write the rows to the server (`WriteBulkAsync`) |

## 2. Checklist: the provider project `cl2j.Database.<Name>`

### 2.1 The command builder

`public class <Name>CommandBuilder : RelationalCommandBuilder`

Public and not sealed, as the built-in ones are, lets others derive it for a related engine; a provider of your
own application may as well be `internal sealed`.

Must implement:

- [ ] **`bool Support(DbConnection connection)`** — true for the driver's connection type only
  (`connection is NpgsqlConnection`). `database.Use(connection)` refuses a connection the builder does not
  support.
- [ ] **`string QuoteIdentifier(string name)`** — used for every table, schema and column name.
  SQL Server `[name]`; MySQL `` `name` `` with a backtick doubled; PostgreSQL `"name"` with a
  double quote doubled (quoting also stops PostgreSQL folding the name to lower case).
- [ ] **`DefaultSchemaName` or `CurrentSchemaExpression`** — the schema of a table whose type names
  none, for `TableExists`. A name is bound as a parameter (SQL Server `"dbo"`); an expression is
  written into the SQL (MySQL `DATABASE()`, PostgreSQL `current_schema()`). Overriding neither
  throws `NotSupportedException` on the first `TableExists`.
- [ ] **`string? MapClrType(Type type, ColumnDescriptor column)`** — the column type for the
  *unwrapped* CLR type (`int?` arrives as `int`). Return `null` for a type you do not map: the base
  throws the "declare one with `[Column(TypeName = ...)]`" error. For a column with a type handler
  the type passed in is the stored type. `TypeName`, `Json`, a handler's `GetColumnType` and the
  ` DEFAULT ...` suffix are handled by the base. Read the column's settings from the descriptor
  (`column.Length`, `column.Decimals`, `column.Required`): they are the resolved ones, a setting
  given [in code](../model-configuration.md) included. For decimals, give `FormatDecimal` those
  settings, as the three built-in providers do:
  `FormatDecimal(new ColumnAttribute { Length = column.Length, Decimals = column.Decimals }, "numeric")`.
  It refuses a decimal without a declared precision. Types to cover: enum, bool, byte,
  short, int, long, float, double, decimal, Guid, string, byte[], DateTime, DateTimeOffset,
  DateOnly, TimeOnly, TimeSpan, char.
- [ ] **`string GetJsonColumnType(ColumnAttribute attribute)`** — SQL Server `varchar(max|n)`;
  PostgreSQL `jsonb` without a length, `varchar(n)` with one.
- [ ] **`string IdentityKeyDeclaration`** — appended to an int/long key the server supplies. SQL Server
  ` IDENTITY(1,1) PRIMARY KEY`; MySQL ` AUTO_INCREMENT PRIMARY KEY`; PostgreSQL
  ` GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY` (`BY DEFAULT`, so a caller can still seed a row).
- [ ] **`string GuidKeyDeclaration`** — appended to a Guid key the server supplies; the server must generate the
  value. SQL Server ` DEFAULT NEWID() PRIMARY KEY`; MySQL ` DEFAULT (UUID()) PRIMARY KEY`
  (8.0.13+); PostgreSQL ` DEFAULT gen_random_uuid() PRIMARY KEY` (13+).
- [ ] **`string GetIdentityRetrieval(TableDescriptor table, ColumnDescriptor identity)`** — a suffix
  appended to the INSERT so that `ExecuteScalar` returns the generated key as **one scalar**. SQL
  Server `;SELECT CAST(SCOPE_IDENTITY() AS int|bigint)`; MySQL `;SELECT LAST_INSERT_ID()` (a `ulong`
  is fine, the core converts); PostgreSQL ` RETURNING {identity.NameFormatted}`.
- [ ] **`Task WriteBulkAsync(BulkWrite write, CancellationToken cancellationToken)`** — write
  `write.Rows` to `write.Table`, all of them or none: [the contract](#the-bulk-write-bulkwrite).

May override:

- [ ] **`int MaxKeysPerStatement`** (default 2000, under SQL Server's 2,100-parameter limit). One
  parameter per key; PostgreSQL accepts up to 65,535 parameters per statement.
- [ ] **`void PrepareParameter(DbParameter parameter, ColumnDescriptor? column)`** — see 2.2.
- [ ] **`bool IsServerSuppliedType(Type storedType)`** and **`bool HasIdentityReadBack(ColumnDescriptor column)`**
  — which keys the server supplies and which are read back: [key rules](../keys.md#key-rules-a-provider-can-change).
- [ ] **`string InsertDefaultsClause`** — what follows `INSERT INTO <table>` to store a row made of defaults, for a
  table whose every column is a key the server supplies. `DEFAULT VALUES` by default (SQL Server, PostgreSQL);
  MySQL says `() VALUES ()`. The core writes such rows itself: `WriteBulkAsync` is not called for them.
- [ ] **`string GetColumnKeyType(ColumnDescriptor column)`** — what follows the data type of a key column, for a
  server key that takes neither of the two declarations above.
- [ ] **`bool IsParameterName(string name)`** — whether a column name can name a parameter as it is.
  By default, what every known driver reads: ASCII letters and digits, `_`, `$`, `#`, `.`, `@` (not
  first) and any non-ASCII character (no whitespace first). Narrow it to what your engine reads. A
  name it refuses is replaced in `ColumnDescriptor.ParameterName`; the replacement keeps ASCII
  letters and digits and turns every other character into `_`.
- [ ] **`StringComparer ParameterNameComparer`** — which parameter names your driver or server takes
  for one; by default `OrdinalIgnoreCase`. Two columns of a table never get names equal under it. Both
  members are read when a type is described.
- [ ] **`TypeMapper CreateTypeMapper(TypeMapper builtIn)`** — the mapper of the provider; by
  default `builtIn`, which answers with the registered handlers and `MapClrType`. Override it to give
  columns handlers of your own (section 4). Called once per command builder; it must not return null.
- [ ] Any statement method, when the engine needs different SQL: override the overload that takes a
  `TableDescriptor` (2.3).

### 2.2 The parameter seam: `PrepareParameter`

Called for **every** parameter the library binds — Insert, Update, UpdateColumn,
Delete, DeleteKey, QueryKey, QueryKeys, Query, QuerySingle, Execute, TableExists — after the core
has set the value, `DbType`, size and precision, and before the command runs. `column` is the
column the value belongs to, or `null` when there is none (a `TableExists` name). It is **not**
called on the bulk path, which writes values itself.

Contract: adjust the parameter in place; never change the meaning of the value, never add or
remove parameters, never rewrite SQL text. Known needs:

- PostgreSQL: a `DateTimeOffset` value → `ToUniversalTime()` (Npgsql refuses another offset); a
  JSON column (`Json`, no `TypeName`, no `Length`) → `NpgsqlDbType.Jsonb` on the `NpgsqlParameter`;
  a `DateTime` arrives as `DbType.DateTime2`, i.e. `timestamp`, which refuses `Kind=Utc` — give it
  `DateTimeKind.Unspecified`.
- MySQL: none known.

### 2.3 Changing a statement

Each statement method takes the `TableDescriptor` of the table it is for: `GetInsertStatement(TableDescriptor table)`, and
so on for `GetTableExistsStatement`, `GetDropTableStatement`, `GetCreateTableStatement`, `GetUpdateStatement`,
`GetUpdateColumnStatement`, `GetDeleteStatement`, `GetQueryStatement` (with and without a filter type),
`GetQueryByKeyStatement` and `GetQueryByKeysStatement`. There is no overload that takes a `Type`.
`GetUpsertStatement` and `GetInsertIfNotExistsStatement` take an `UpsertDescriptor` instead: see
[Upsert statements](../extending.md#upsert-statements).

- **Override the member that takes the `TableDescriptor`.** It serves the default table and any other one.
- Take every name from the descriptor (`table.NameFormatted`, `table.Name`, `table.Schema`, the
  columns), never from the type, and return it as `TextStatement.TableDescriptor`.
- **Read the descriptor, never write to it.** It is cached and shared by every call on the database, so its
  properties are `init` and `Columns` and `Keys` are read-only lists. To describe another table, build a new
  `TableDescriptor` (and `ColumnDescriptor`) with an object initializer. The `ColumnAttribute` of a described
  column (`column.ColumnAttribute`, and the one `GetJsonColumnType` receives) is frozen too: writing to one of
  its settings throws `InvalidOperationException`.
- **The text depends on the table alone.** For the default table of a type, each statement is asked for once and
  kept with the command builder: a method is not called again when something else changes.
- Keep the parameter names the base uses: the core binds by name. The parameter of a column is
  `FormatParameterName(column.ParameterName)`, not `column.Name`.
- Calling one with `null` or `default` binds to this member and throws `ArgumentNullException`: there is no table
  to describe.

### 2.4 Registration and the `IDatabase` class

Write a `BaseDatabase` whose `CreateConnection()` opens a connection of the driver and returns it, and an
`Add<Name>Database` that calls `AddDatabaseProvider`. The `AcmeDatabase` class is in
[the sample](../extending.md#another-database-engine); this is its registration with a command builder made from
the services of the application:

<!-- compiled: ProvidersImplementingAProvider3 -->
```cs
public static class AcmeRegistrationFromServices
{
    public static IDatabaseBuilder AddAcmeDatabaseFromServices(this IServiceCollection services, string? name, Action<DatabaseOptions> configure)
        => services.AddDatabaseProvider(name, configure,
            _ => new AcmeCommandBuilder(),
            (options, commandBuilder, logger) => new AcmeDatabase(options.ConnectionString!, options, logger, commandBuilder));
}
```

`AddDatabaseProvider` registers the command builder, the options (validated when the host starts) and the `IDatabase`,
and returns the `IDatabaseBuilder` that later per-database features hang their extension methods on. A `null` name is
the default database. The factory of the command builder is given the service provider (`Func<IServiceProvider,
ICommandBuilder>`) or nothing (`Func<ICommandBuilder>`); it is called once for the database and must return a new
instance, one builder per database: the instance another database uses is refused with an
`InvalidOperationException`. `BaseDatabase` carries the builder, the options and the logger to every session the
database opens, so nothing is process-wide.

These classes stay per provider on purpose: a shared base would save a few lines and add a public type.

### 2.5 Project

- [ ] Copy `cl2j.Database.SqlServer.csproj`: `IsPackable=true`, a NuGet `Description`, a reference
  to the driver and to `cl2j.Database`. No version: the repository publishes one shared version.
- [ ] Add it to `dotnet-toolkit.slnx`.
- [ ] A section in `cl2j.Database/README.md`: type mapping, bulk-insert strategy, and every
  behaviour that differs from SQL Server (offset kept or dropped, fractional digits, collation,
  size limits).

## The bulk write: `BulkWrite`

The library calls `WriteBulkAsync(BulkWrite write, CancellationToken cancellationToken)` once for each bulk
insert, an empty one included. Only the library makes a `BulkWrite`.

| Member | What it holds |
|---|---|
| `Connection` | The connection to write on. Cast it to the driver's type and throw a `DatabaseException` naming the type received when it is another. |
| `Transaction` | The caller's transaction, or `null`. |
| `Table` | The destination; write `Table.NameFormatted`. |
| `Columns` | The columns to write: keys the server supplies are not among them. |
| `Rows` | A forward-only `DbDataReader` over the caller's items. |
| `TimeoutSeconds` | The bulk insert timeout of the database or session that runs the operation, in seconds; 0 means no limit. |

- **Stored values, in column order.** The reader has one column for each entry of `Columns`, in the same order,
  named by `ColumnDescriptor.Name`. The values are already converted: JSON is its text, a type handler has
  been applied, an enum is its integer. Each is of the type `GetFieldType` reports for its column, or
  `DBNull`. `ColumnDescriptor.DeclaredType` is the column type a property or a handler named, for an API that
  needs it.
- **Read it once, row by row.** The rows are made from the items as you ask for them; a provider that collects
  them first keeps the whole batch in memory.
- **`Rows` is valid only until `WriteBulkAsync` returns.** Do not keep it.
- **`HasRows` reads the first item**, to say whether there is anything to write: it generates that item's key,
  and can throw the failure of the source, as `Read` does. A reader that threw goes on throwing.
- **Take the timeout from `TimeoutSeconds`**, not from the options of the connection.
- **All the rows or none.** Without a caller's transaction, make the write atomic, with a transaction of your
  own if the bulk API is not atomic by itself; with one, use it. A source fails while you read, after other rows
  may have been sent: abandon or roll back the write, leave the connection usable, and let the source's
  exception reach the caller. Check what your driver does when the data it is reading throws: `MySqlBulkCopy`
  breaks the connection, so the MySQL provider ends the enumeration it gives it and throws afterwards.
- **Use ADO.NET only on `write.Connection`.** Until `WriteBulkAsync` returns, any cl2j.Database operation on it
  throws `InvalidOperationException`, yours included. Use another connection for that.
- **Pass the cancellation token** to the driver, and read no further once it is cancelled.

The [sample provider](../extending.md#another-database-engine) has the plainest write, one `INSERT` per row;
it is run by `DocumentationSamplesTests` in the PostgreSQL integration tests. `BulkInsertStreamingTestsBase`
checks a provider's write against a server: a source that fails, a cancellation, the timeout, keys on a lazy
source and the connection afterwards.

## 3. Checklist: the integration tests `cl2j.Database.<Name>.IntegrationTests`

The provider-neutral tests live in `cl2j.Database.IntegrationTests.Shared` as abstract
`XxxTestsBase` classes. A provider runs them by supplying a fixture and one thin class per base.

- [ ] Reference `cl2j.Database.IntegrationTests.Shared`, the provider, xUnit and the Testcontainers
  module for the engine (pin the image: `mysql:8.4`, `postgres:17`).
- [ ] A fixture implementing **`IDatabaseFixture`**, shared through an xUnit collection:
  - `string ConnectionString`;
  - `Task<DbConnection> OpenAsync()` — a new, open connection per call;
  - `IDatabase CreateDatabase(DatabaseOptions options, ILogger logger)` — the provider's `IDatabase`;
  - `IDatabaseBuilder AddDatabase(IServiceCollection services, string? name, Action<DatabaseOptions> configure)`
    — the provider's registration extension, which the shared `DependencyInjectionTestsBase` drives;
  - `Type ConnectionType` — compared exactly (`SqlConnection`);
  - `Type ServerExceptionType` — the exact type the driver throws for a rejected statement
    (`SqlException`, `MySqlException`, `PostgresException`);
  - `string CatalogScopeFilter` — appended to `INFORMATION_SCHEMA.COLUMNS` queries: SQL Server
    `""`, MySQL `" AND TABLE_SCHEMA = DATABASE()"`, PostgreSQL `" AND TABLE_SCHEMA = current_schema()"`;
  - `IDatabase Database` and `ICommandBuilder CommandBuilder` — the provider's database over the test server,
    for tests that bring their own connection (`Database.Use(connection)`) or quote a name as the provider does.
- [ ] One `[Collection(...)] public class XxxTests(<Name>Fixture fixture) : XxxTestsBase(fixture)`
  for each base: `BulkAndBatch`, `BulkInsertStreaming`, `ConnectionGap`, `DatabaseFacade`, `DependencyInjection`, `Existence`, `GeneratedKey`,
  `KeyAndJsonFix`, `KnownDefect`, `NullableColumn`, `Reader`, `ReaderParity`, `RoundTrip`, `StringKeyInsert`,
  `Transaction`, `TypeEdgeValue`, `TypeKeyAndForeignTable`, `TypeMatrix`, `WideValue`.
- [ ] Override the hooks whose default — always SQL Server's value — does not hold:

| Hook | SQL Server default | Notes for other engines |
|---|---|---|
| `ReaderTestsBase.MomentValue` | `2026-09-06 14:30:15 -04:00` | equality compares instants; MySQL drops the offset, so use UTC there |
| `NullableColumnTestsBase.IntTypeName` / `DateTimeTypeName` / `GuidTypeName` | `int` / `datetime2` / `uniqueidentifier` | catalog `DATA_TYPE` of `int?`, `DateTime?`, `Guid?` |
| `WideValueTestsBase.LongTypeName` / `DoubleTypeName` / `GuidTypeName` | `bigint` / `float` / `uniqueidentifier` | catalog `DATA_TYPE` of `long`, `double`, `Guid` |
| `BulkAndBatchTestsBase.BulkRowCount` | 500 | rows in the bulk test |
| `BulkAndBatchTestsBase.KeyBatchRowCount` | 2500 | must exceed `MaxKeysPerStatement`, so the split is exercised |
| `TypeTestsBase.TemporalFractionalDigits` | 7 | 6 on MySQL and PostgreSQL |
| `TypeTestsBase.ValueToWrite(object)` | identity | MySQL `datetime` starts at year 1000: move the minimum dates |
| `TypeTestsBase.ExpectedValue(object)` | identity | a `DateTimeOffset` comes back as `ToUniversalTime()` on MySQL and PostgreSQL |
| `TypeMatrixTestsBase.ExpectedColumnType(Type)` | SQL Server catalog names | the catalog `DATA_TYPE` per mapped type (below) |
| `TypeEdgeValueTestsBase.StoresNonFiniteDoubles` | false | PostgreSQL stores NaN and ±Infinity (unverified) |
| `TypeEdgeValueTestsBase.RefusesTimeSpanOutsideADay` | true | false for MySQL `time` and PostgreSQL `interval` |

  The `TypeTestsBase` hooks are inherited by both the matrix and the edge-value bases: override them
  in both derived classes, forwarding to one static helper.

  Expected `ExpectedColumnType` values (from the spikes):
  - PostgreSQL: boolean; smallint (byte, short); integer (int, enum); bigint; real;
    double precision; numeric; uuid; text; bytea; timestamp without time zone;
    timestamp with time zone; date; time without time zone (TimeOnly); interval (TimeSpan);
    character.
  - MySQL: tinyint (bool, byte); smallint; int; bigint; double (float and double); decimal; char (Guid, char);
    varchar (a string with a length); longblob; datetime (DateTime, DateTimeOffset); date; time (TimeOnly, TimeSpan).

- [ ] Raw SQL in a test is written with `[Name]` and passed through `TestSql.Quote(connection, sql)`,
  which applies the provider's quoting.
- [ ] Provider-only behaviour — offsets, collation, precision, value too long, duplicate keys in a
  bulk load, a second connection configuration (run a base twice through a fixture adapter) — goes
  in provider-specific test classes, not in the shared bases.
- [ ] Not yet proven off SQL Server; expect to adjust: denormal `float`/`double` values, all three
  `DateTimeKind`s on `DateTime`, `decimal(38,28)`, and the supplied-Guid-key test.

## 4. The reader

The row reader is generated at build time for the consumer's entities, or built at run time for a
type the generator does not see (see [How rows are read](../row-reader.md)). Either way it is cached
per entity type (per database with type handlers), never per provider, so it must work for every driver. It already accepts what the known drivers hand back for a property type:

| Property | Accepted from the driver |
|---|---|
| `byte` | `byte`, or any integer converted with overflow checking (Npgsql: `short`) |
| `char` | `char` or a one-character `string` |
| `DateOnly` | `DateOnly` or `DateTime` |
| `TimeOnly` | `TimeOnly` or `TimeSpan` |
| `DateTimeOffset` | `DateTimeOffset`, or `DateTime` read as UTC (`Local` converted first) |
| enum | the integer |
| `float` | `float`, or any other number converted (MySQL keeps a float in a `double` column) |

If a new driver hands back yet another shape, nothing in the library has to change: give the columns
concerned a type handler from the provider's own [type mapper](../extending.md#extend-the-type-mapping).
For a driver that hands booleans over as numbers:

<!-- compiled: ProvidersImplementingAProvider4 -->
```cs
// The command builder of the provider (derived from the MySQL one here, to be complete)
public class FlagsCommandBuilder : MySqlCommandBuilder
{
    protected override TypeMapper CreateTypeMapper(TypeMapper builtIn) => new NumericFlags(builtIn);
}

internal sealed class NumericFlags(TypeMapper inner) : DelegatingTypeMapper(inner)
{
    private static readonly NumericFlagHandler Flag = new();

    // The built-in mapper first, so a handler registered for bool wins.
    public override TypeHandler? GetHandler(ColumnDescriptor column)
        => base.GetHandler(column)
            ?? ((Nullable.GetUnderlyingType(column.Property.PropertyType) ?? column.Property.PropertyType) == typeof(bool) ? Flag : null);
}

internal sealed class NumericFlagHandler : TypeHandler<bool, int>
{
    public override int ToStored(bool value) => value ? 1 : 0;

    public override bool FromStored(int value) => value != 0;

    public override string? GetColumnType(ColumnDescriptor column) => "number(1)";
}
```

The handler reads the stored type as a required column of that type is read; override `Read` to use an
accessor of the driver. A consumer's `UseTypeMapper` is given this mapper, so theirs composes with
yours. An entity with a handler on a built-in type or an enum is read by the run-time reader (slower
first read); the others keep their generated reader. Cover the shape with a read of a real row.

## 5. Running the tests

Integration tests start the server in Docker through Testcontainers and fail rather than skip when
Docker is missing. On Windows machines with Smart App Control, freshly built test assemblies are
blocked (0x800711C7): run the tests in WSL from a clone outside `/mnt/c`.
