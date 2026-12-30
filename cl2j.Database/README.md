# cl2j.Database

**Describe a table with a class. Get the SQL, the mapping and a 1.6-second million-row bulk insert, without a `DbContext`.**

Hand-writing `INSERT`, `UPDATE` and row-mapping code for every table is slow to write and easy to get wrong. `cl2j.Database` takes a few attributes on a plain class, and `Insert`, `Update`, `Query`, `QueryKey`, `BulkInsert` and `CreateTable` are written for you, at the speed of hand-written ADO.NET. It runs on **SQL Server, MySQL (8.0+) and PostgreSQL (13+)**.

<!-- compiled: Readme1 -->
```cs
public class Sale
{
    [Column(IsKey = true, KeyGenerator = typeof(GuidV7KeyGenerator))]
    public Guid Id { get; set; }                            // a version 7 Guid, generated on insert

    [Column(Length = 100, Required = true)]
    public string Customer { get; set; } = null!;

    [Column(Length = 18, Decimals = 2, Required = true)]
    public decimal Total { get; set; }

    [Column(Json = true)]                                   // stored as JSON, no converter to write
    public List<string> Lines { get; set; } = [];
}
```

The table takes the name of the class and a column the name of its property: write a name only when it differs. A column accepts `NULL` unless it says `Required = true`, whatever the C# type says ([the rules](#defining-an-entity)).

<!-- compiled: Readme2 -->
```cs
var sales = database.Table<Sale>();
await sales.CreateTableIfRequired();

var sale = new Sale { Customer = "Ada", Total = 42m, Lines = ["tea", "cake"] };
await sales.Insert(sale);                                               // sale.Id is set
var byAda = await sales.Query(new { Customer = "Ada" });                // WHERE Customer = @Customer
var same = await sales.QueryKey(sale.Id);                               // by the key column

var manySales = Enumerable.Range(0, 1000).Select(i => new Sale { Customer = "c" + i, Total = i });
await sales.BulkInsert(manySales);                                      // one SqlBulkCopy call
```

# Why cl2j.Database

- **The speed of hand-written ADO.NET.** Reads are within 4 percent of a hand-written loop from one row to 10,000: a list of 10,000 rows takes 4.32 ms and allocates 1,487 KB, and a one-row read allocates 6.48 KB, about 1.1 times what the hand-written code allocates.
- **Bulk insert is built in, and fast.** 1,000,000 rows in 1.1 to 1.2 s (1.15 s and 1.14 s in two passes), against 1.47 s for a hand-written `SqlBulkCopy` fed from a `DataTable`; at 10,000 rows it takes 41 ms against 22 ms (30 ms against 24 ms in the second pass), or 24 ms for the same hand-written copy in a transaction, which `BulkInsert` has: a copy that fails or is cancelled writes nothing.
- **The SQL is written for you.** `CreateTable`, `Insert`, `Update`, `Delete`, `QueryKey`, `QueryKeys` (batched) and queries by example come from the class.
- **JSON columns with one attribute:** `Json = true`.
- **Extensible per database:** your own property types, another storage rule for a built-in type, provider-specific columns, your own key generator, another engine ([Extending](#extending-cl2jdatabase)).
- **Generated keys of any type.** A key generator makes version 7 Guids, prefixed strings or the values of your own generator, and `NewKey()` gives one before the insert.
- **Plan-cache-friendly parameters.** They are declared from the column, not from the value, so the server's plan cache stays small and a `varchar` key stays seekable ([details](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/parameters-and-plan-cache.md)).
- **Three database engines behind one API:** SQL Server, MySQL and PostgreSQL, each tested against a real server.
- **18 types round-tripped against a real SQL Server**, with what each keeps and loses written down ([Type mapping](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/type-mapping.md)); the MySQL and PostgreSQL pages list their own mapping.

Numbers come from the [benchmarks](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/benchmarks/README.md): the first of two passes of version 7.1.0, one workstation, SQL Server only, in a local container, steady state. Read them as ratios, not as absolute times.

**Lightweight by design, which means no LINQ, no migrations and no change tracking.** It handles one table per call: for joins, you write the SQL. The row readers are generated at build time, so nothing is compiled at run time ([How rows are read](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/row-reader.md)).

# Getting started

```powershell
Install-Package cl2j.Database
Install-Package cl2j.Database.SqlServer   # or cl2j.Database.MySql, or cl2j.Database.PostgreSql
```

- `cl2j.Database` is the abstraction: attributes, `IDatabase`, sessions, key generators.
- A provider package, one per database engine:

  | Package | Database | Built on | Page |
  |---|---|---|---|
  | `cl2j.Database.SqlServer` | SQL Server | `Microsoft.Data.SqlClient` | [SQL Server provider](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/providers/sqlserver.md) |
  | `cl2j.Database.MySql` | MySQL 8.0 or later | `MySqlConnector` | [MySQL provider](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/providers/mysql.md) |
  | `cl2j.Database.PostgreSql` | PostgreSQL 13 or later | `Npgsql` | [PostgreSQL provider](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/providers/postgresql.md) |

- Optional, for SQL Server and Azure SQL Database: [`cl2j.Database.SqlServer.Maintenance`](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/providers/sqlserver-maintenance.md) refreshes stale statistics and rebuilds half-empty indexes within a time budget, for a database with no agent to schedule that work.

  The examples below use SQL Server; the provider pages show the same wiring for the other two. To write another provider, see [Implementing a provider](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/providers/implementing-a-provider.md); a related engine can be supported by [deriving one of these three](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/providers/implementing-a-provider.md#a-related-engine-derive-a-provider) and overriding what differs.
- Target framework: `net10.0`. It replaces `cl2j.DataStore.Database-deprecated` (see [Migrating](#migrating-from-cl2jdatastoredatabase-deprecated)).

Wiring is one call per provider, `services.AddSqlServerDatabase(...)` or its MySQL and PostgreSQL siblings: see [Wiring it up](#wiring-it-up) below, or the [Getting started](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/getting-started.md) page.

# Features

Every page lists what the repository's tests prove and says plainly what the library does not do.

| Feature | Page |
|---|---|
| Install, wiring, a first CRUD, running without a host | [Getting started](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/getting-started.md) |
| Tables as classes: `[Table]`, `[Column]`, `[ForeignKey]`, `[Ignore]` | [Entities and attributes](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/entities-and-attributes.md) |
| The same entity in another table: a view named at run time, or a table mapped per database | [Another table](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/extending.md#another-table) |
| A class described in code with `Entity<T>`, per database, for a class that cannot carry the attributes | [Model configuration](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/model-configuration.md) |
| Rules for every class of one database: table and column naming, the key, the default string length | [Conventions](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/model-configuration.md#conventions) |
| Who supplies a key (server, key generator, caller), key generators of any type, typed ids, `NewKey<TKey>`, identity, string keys | [Keys](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/keys.md) |
| Queries by example, by key and by batch of keys, raw SQL, interpolated SQL with `Sql($"...")` (every hole a parameter), `AnsiString` for a `varchar` column, `Exists`, streaming with `IAsyncEnumerable<T>` | [Queries](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/queries.md) |
| Insert, update (whole row or one column), delete, `Upsert` and `InsertIfNotExists` | [Insert, update and delete](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/insert-update-delete.md) |
| Bulk insert from a list or a lazy sequence, streamed | [Bulk insert](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/bulk-insert.md) |
| Properties stored as JSON | [JSON columns](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/json-columns.md) |
| Properties of your own types (`Email`, `Money`, `OrderId`) through type handlers | [Type handlers](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/type-handlers.md) |
| Extending: own types, built-in type overrides, provider-specific columns, the type mapping itself, key generators, other engines | [Extending cl2j.Database](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/extending.md) |
| Commit and rollback across several writes | [Transactions](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/transactions.md) |
| One connection for several operations, with or without a transaction; sharing a connection and transaction with another library, in either direction (`OpenSession`, `BeginTransaction`, `Use`) | [Sessions](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/sessions.md) |
| Create, drop and check tables, foreign keys, defaults | [Schema](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/schema.md) |
| 18 tested types, what each keeps and loses | [Type mapping](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/type-mapping.md) |
| Parameter declarations and plan-cache behaviour | [Parameters and the plan cache](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/parameters-and-plan-cache.md) |
| Row readers generated at build time, the run-time fallback, Native AOT notes | [How rows are read](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/row-reader.md) |
| Exceptions and logging | [Errors and diagnostics](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/errors-and-diagnostics.md) |
| The non-obvious behaviour, in one list | [Edge cases](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/edge-cases.md) |
| Per-database specifics | [SQL Server](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/providers/sqlserver.md), [MySQL](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/providers/mysql.md), [PostgreSQL](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/providers/postgresql.md) |
| Writing a provider for another database | [Implementing a provider](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/providers/implementing-a-provider.md) |


# Wiring it up

The provider is registered **in the container**, in one call. This is the SQL Server version; MySQL and PostgreSQL use `AddMySqlDatabase` and `AddPostgreSqlDatabase` with the same shape (see their provider pages):

<!-- compiled: Readme3 -->
```cs
services.AddSqlServerDatabase(o => o.ConnectionString = connectionString);
```

`IDatabase` is then injected like any service. A table is a view of it, `database.Table<T>()`, and each call on the view opens a connection and gives it back:

<!-- compiled: Readme4 -->
```cs
public class Order
{
    [Column(IsKey = true)]
    public int Id { get; set; }

    [Column(Length = 18, Decimals = 2)]
    public decimal Total { get; set; }
}

public class OrderService(IDatabase database)
{
    public Task<List<Order>> Recent()
        => database.Query<Order>("SELECT * FROM [Order] ORDER BY [Id] DESC");
}
```

What the registration does:

- Registers the provider's `ICommandBuilder`, the `DatabaseOptions` (with the options system) and `IDatabase`, all as singletons, and calls `AddLogging()`. The logger comes from `ILoggerFactory.CreateLogger("cl2j.Database")`, so the category `cl2j.Database` can be filtered in `Logging:LogLevel`.
- **Validates the configuration when the host starts**, not at the first query. A missing connection string, an undefined `TraceLevel` or `ExceptionLevel`, or a negative `BulkInsertTimeout` stop the host with an `OptionsValidationException` whose message names the setting:

  ```
  Microsoft.Extensions.Options.OptionsValidationException: DatabaseOptions: ConnectionString is required.
  ```

- Returns an `IDatabaseBuilder` (`Services` and `Name`), the hook for per-database extensions: [type handlers](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/type-handlers.md) are registered on it, with `.AddTypeHandler<Email, string>(e => e.Address, s => new Email(s))`, a class is described in code with `.Entity<T>(...)`, and the type mapping of the database is extended or replaced with `.UseTypeMapper(ours => new HouseRules(ours))`.

## Which options and logger apply

Every operation of a database, and of the sessions it opens, uses **the command builder, the options and the logger of that database**: the ones you configured in the registration. Statement tracing goes to its logger at its `TraceLevel`, and `BulkInsert` uses its `BulkInsertTimeout`. Nothing is process-wide, so two databases of one application cannot disagree.

A connection you open yourself (`new SqlConnection(...)`) is given to `database.Use(connection)`, and the session it returns has the same configuration ([Sessions](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/sessions.md)).

## Several configurations in one process

Give each registration a name and resolve it by key. Each keeps its own options, logger, command builder and key generators, and they can target different providers:

<!-- compiled: Readme5 -->
```cs
services.AddSqlServerDatabase("orders", o => o.ConnectionString = connectionString);
services.AddPostgreSqlDatabase("reporting", o =>
{
    o.ConnectionString = connectionString;
    o.BulkInsertTimeout = TimeSpan.FromMinutes(10);
});
```

<!-- compiled: Readme6 -->
```cs
public class ReportService([FromKeyedServices("reporting")] IDatabase reporting)
{
    public Task<int> Rows() => reporting.Execute("SELECT 1");
}
```

A name can be used once (a second registration with the same name throws), and a named registration does not provide the unnamed `IDatabase`. Its options are read with `IOptionsMonitor<DatabaseOptions>.Get("reporting")`.

> **No compiler at run time.** The row-to-object readers are written at build time by a source generator that ships inside the `cl2j.Database` package, so there is nothing extra to deploy and no compile on the first read. A type the generator cannot see is read by a reader the runtime builds from an expression tree, which needs no compiler either. See [How rows are read](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/row-reader.md), including what this means for Native AOT and trimming.

More: [Getting started](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/getting-started.md).

# Defining an entity

A table is a class with attributes from `cl2j.Database.DataAnnotations`. Every public readable property is a column unless it carries `[Ignore]`. The class needs a public parameterless constructor, and every mapped property needs a public setter.

<!-- compiled: Readme7 -->
```cs
[Table("Sample", Schema = "dbo")]
public class Sample
{
    [Column(IsKey = true, KeyGenerator = typeof(GuidV7KeyGenerator))]
    public Guid Id { get; set; }

    [Column(Length = 100, Required = true)]
    public string Name { get; set; } = null!;

    [Column(Length = 500)]                           // nullable: Required is false
    public string? Note { get; set; }

    [Column(Length = 18, Decimals = 2)]
    public decimal Price { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    [Column(Json = true)]                            // serialized to an nvarchar(max) column (SQL Server)
    public List<string> Tags { get; set; } = [];

    [Ignore]
    public string DisplayName => Name.ToUpperInvariant();
}
```

| Attribute | Properties |
|---|---|
| `[Table(name)]` | `Name`, `Schema` of the default table (a view or a mapping can name [another](#another-table)). Without the attribute the table name is the class name. |
| `[Column]` | `Name` (defaults to the property name), `TypeName` (raw provider type, overrides the mapping), `Length`, `Decimals`, `IsKey`, `KeySource`, `KeyGenerator`, `Required`, `Json`, `Default` |
| `[ForeignKey(name, referenceTable, referenceField, referenceSchema)]` | Emitted as a constraint by `CreateTable`. `referenceSchema` is optional. |
| `[Ignore]` | The property is not a column. |

- **Names are optional.** `[Table("Sales")]` and `[Column(Name = "client_name")]` are for a name that differs from the class or the property, or that a [naming convention](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/model-configuration.md#conventions) must not change. A property that needs no setting needs no `[Column]`.
- **`Required = true` makes a column `NOT NULL`**, and reading a `NULL` from it throws. The C# type does not: `string` and `string?` declare the same nullable column, and a `NULL` in a `decimal` without `Required` reads as `0`. Keys and non-nullable enums are `NOT NULL` without it.

Details: [Entities and attributes](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/entities-and-attributes.md).

A class that cannot carry these attributes, or whose attributes should say something else on one database, is described in code with `Entity<T>` on the database's builder: its table, its keys, and the settings of its columns. Code wins over the attribute, setting by setting, and an invalid model stops the host at start. See [Model configuration](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/model-configuration.md).

Rules that apply to every class of one database (a naming scheme such as snake_case, the property that is the key, a default string length) are set once with `Conventions`. See [Conventions](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/model-configuration.md#conventions).

## Keys

A key says who supplies its value: `IsKey = true` marks the column, `KeySource` and `KeyGenerator` say where the value comes from.

| Source | Meaning |
|---|---|
| `Server` | The server supplies it: an `int` or `long` is an identity and a `Guid` is `DEFAULT NEWID()` (or the provider's equivalent). `Insert` writes an identity back onto the entity. This is the default of a single `int`, `long` or `Guid` key. |
| `Generator` | A key generator makes it: `Insert` and `BulkInsert` write the value to the property, so the entity you passed has its key after the call. `KeyGenerator = typeof(G)` names the generator, of any key type: `GuidV7KeyGenerator`, `PrefixedStringKeyGenerator`, or your own. |
| `Caller` | You supply it: the value is sent as set. This is the default of a `string` key, and of one with no generator. |

If no column declares a key, a column named `Id` is the key. Several key columns make a composite primary key, each with a source of its own, and `Update` and `Delete(entity)` use all of them. `QueryKey` and `DeleteKey` need exactly one key column. `database.Table<T>().NewKey()` returns a new value from the generator of the key before the insert. See [Keys](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/keys.md) for the defaults by type, typed ids and the rules a provider can change.

A string key a generator makes is a prefix and 32 hexadecimal characters, which has to fit `Length`: `[Column(KeyPrefix = "sal_")]` (or `Prefixed("sal_")` in code) gives `sal_` and a version 7 Guid, 36 characters. `KeyOrdering = KeyOrdering.Random` makes the digits random instead; with the default, time-ordered digits, the start of a key is not unique. A short prefix makes an identifier in a log attributable to its table.

## Type mapping (SQL Server)

`bool` -> `bit`, `byte` -> `tinyint`, `short` -> `smallint`, `int` -> `int`, `long` -> `bigint`, `float` -> `real`, `double` -> `float`, `decimal` -> `decimal(Length,Decimals)` (**`Length` is required**), `Guid` -> `uniqueidentifier`, `string` -> `varchar(Length)` or `varchar(max)`, `byte[]` -> `varbinary`, `DateTime` -> `datetime2`, `DateTimeOffset` -> `datetimeoffset`, `DateOnly` -> `date`, `TimeOnly`/`TimeSpan` -> `time`, `char` -> `char(1)`, enums -> `int` (not null), `Json = true` -> `nvarchar(max)` (`nvarchar(Length)`). Nullable value types are unwrapped. Any other type needs `[Column(TypeName = "...")]` or a [type handler](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/type-handlers.md); without either, `CreateTable` throws `No column type for '...'`. A [type mapper](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/extending.md#extend-the-type-mapping) extends or replaces this table on one database.

Three things to know:

- **`string` and `char` columns are `varchar`, not `nvarchar`** (JSON columns are `nvarchar`). A character outside the column collation is stored as `?` or a look-alike, with no error. Use `TypeName = "nvarchar(100)"` when you need Unicode, and on a key or a `match` column whose values come from people ([which values](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/type-mapping.md#strings-are-varchar-not-nvarchar)).
- **`Default` is appended to the DDL as `DEFAULT <value>`, but the library's own `Insert` never relies on it:** it sends every column the server does not supply, so a `null` property is written as `NULL`.
- **A key of type `Guid` the server supplies is left to the server** (`DEFAULT NEWID()`): on `Insert`, a value set on the property is ignored.

What each type keeps and loses (`DateTime` loses its `Kind`, `TimeSpan` is limited to under a day, a `decimal` is rounded to `Decimals`, and so on) is in [Type mapping](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/type-mapping.md).

# Operations

`database.Table<T>()` is the view of one table: each call on it opens a connection for the call. The raw SQL operations (`Query<T>(sql)`, `QuerySingle<T>(sql)`, `Execute(sql)`, `QueryStream<T>(sql)`, `Sql($"...")`) are on `IDatabase` itself. For several operations on one connection, or a transaction, `OpenSession()` and `BeginTransaction()` return a session with the same operations ([Sessions](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/sessions.md)).

<!-- compiled: Readme8 -->
```cs
public class SampleRepository(IDatabase database)
{
    private readonly IDatabaseTable<Sample> samples = database.Table<Sample>();

    public Task<List<Sample>> All() => samples.Query();

    // WHERE built from the properties of the anonymous object (combined with AND, equality).
    public Task<List<Sample>> ByName(string name) => samples.Query(new { Name = name });

    public Task<Sample?> One(string name) => samples.QuerySingle(new { Name = name });

    public Task<List<Sample>> ByIds(IEnumerable<Guid> ids) => samples.QueryKeys(ids.Cast<object>());

    // Raw SQL, parameters from an anonymous object.
    public Task<List<Sample>> Cheap(decimal max)
        => database.Query<Sample>("SELECT * FROM [Sample] WHERE [Price] < @max", new { max });

    public Task<bool> Exists(string name) => samples.Exists(new { Name = name });

    // The generated key is written to the entity.
    public Task Add(Sample sample) => samples.Insert(sample);

    // WHERE on the key column(s).
    public Task Save(Sample sample) => samples.Update(sample);

    // Updates a single column (keys go into the WHERE clause).
    public Task Rename(Sample sample, string name) => samples.UpdateColumn(sample, "Name", name);

    public Task Remove(Guid id) => samples.DeleteKey(id);

    public Task<int> Purge() => database.Execute("DELETE FROM [Sample] WHERE [Price] = 0");
}
```

Schema, bulk insert and a transaction:

<!-- compiled: Readme9 -->
```cs
var samples = database.Table<Sample>();
await samples.CreateTableIfRequired();                        // also: TableExists, CreateTable, DropTable, DropTableIfExists

await samples.BulkInsert([new Sample { Name = "Ada", Price = 1m }, new Sample { Name = "Bob", Price = 2m }]);   // SqlBulkCopy; generated keys are set as the rows are read
var one = (await samples.Query(new { Name = "Ada" })).Single();
var same = await samples.QueryKey(one.Id);                    // by the single key column
var some = await samples.QueryKeys([one.Id]);                 // IN (...) queries, batched; keys is IEnumerable<object>

await using (var session = await database.BeginTransaction())
{
    await session.Table<Sample>().Delete(one);                // by the key column(s) of the instance
    await session.Commit();                                   // disposed without a commit: rolled back
}
```

Notes:

- A query by example with a `null` property matches nothing (it becomes `= NULL`); write `IS NULL` in SQL for that.
- `Insert<TOut>(item)` returns the value of the `IDENTITY` column for `int`/`long` keys. `Insert` also writes that value onto the entity's key property; `BulkInsert` does not read identities back.
- `BulkInsert` leaves out the same key columns as `Insert`: the keys the server supplies. A key with a generator is generated as the rows are read, and a caller key is sent. The rows are streamed: a lazy sequence is read once, during the write, and until it is over no other operation of the library may use that connection. It uses `DatabaseOptions.BulkInsertTimeout` of the database or session that runs it, or the connection timeout when it is unset. It is not on `IDatabase`.
- `Upsert(item)` adds the row or writes the one with its key, and `InsertIfNotExists(item)` adds it only when it is absent; both can name a unique column instead of the key (not on MySQL). See [Upsert and InsertIfNotExists](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/insert-update-delete.md#upsert-and-insertifnotexists).
- `CreateTable` generates a `CREATE TABLE` from the attributes; it does not migrate an existing table, and it does not create the schema.
- `BuildSelectStatement(sql)` on a table view returns the `SELECT` the library would build for `T`, optionally followed by your own `WHERE`/`ORDER BY` text.

More: [Queries](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/queries.md), [Insert, update and delete](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/insert-update-delete.md), [Bulk insert](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/bulk-insert.md), [Transactions](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/transactions.md).

## Another table

`[Table]` names the default table, not the only one. A **view**, `Table<T>(name, schema)` on a database or a session, runs every operation that names a table on the one you give: DDL, insert, bulk insert, update, delete and queries. `MapTable<T>` moves a type to another table for a whole database.

<!-- compiled: Readme10 -->
```cs
var archive = database.Table<Sample>("SampleArchive");            // opens a connection per operation
await archive.CreateTableIfRequired();
await archive.BulkInsert([new Sample { Name = "Old", Price = 3m }]);
var found = await archive.Query(new { Name = "Old" });

// On a session, the view carries its transaction
await using var session = await database.BeginTransaction();
await session.Table<Sample>("SampleArchive").Insert(new Sample { Name = "New", Price = 4m });
await session.Commit();
```

<!-- compiled: Readme11 -->
```cs
// For every operation of one database
services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
    .MapTable<Sample>("TenantSamples");
```

The view's name wins over `MapTable`, which wins over `[Table]`, which wins over the class name. A view or a mapping without a schema means the server's default one. Raw SQL is never rewritten, and a `[ForeignKey]` keeps referencing the table its attribute names. The whole example, the cost and the limits: [Another table](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/extending.md#another-table).

# Extending cl2j.Database

A property can have a type of your own. A **type handler**, registered on a database, converts it to and from a stored type; the DDL, the parameters, the bulk insert and the reads follow:

<!-- compiled: Readme12 -->
```cs
public sealed record Email(string Address);

[Table("Subscribers")]
public class Subscriber
{
    public int Id { get; set; }

    [Column(Length = 100)]
    public Email Contact { get; set; } = null!;
}
```

<!-- compiled: Readme13 -->
```cs
services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
    .AddTypeHandler<Email, string>(email => email.Address, address => new Email(address));

await using var provider = services.BuildServiceProvider();
var subscribers = provider.GetRequiredService<IDatabase>().Table<Subscriber>();

await subscribers.DropTableIfExists();
await subscribers.CreateTable();                             // Contact is varchar(100)
await subscribers.Insert(new Subscriber { Contact = new Email("ada@example.com") });

var found = await subscribers.Query(new { Contact = new Email("ada@example.com") });
Console.WriteLine(found.Single().Contact.Address);           // ada@example.com
```

The same seam replaces how a built-in type or an enum is stored and declares provider-specific columns (`jsonb`, arrays, spatial types). When the rule depends on the column rather than on its type, a **type mapper** (`UseTypeMapper`) extends or replaces the whole mapping of a database. Keys and whole database engines can be replaced too. [Extending cl2j.Database](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/extending.md) shows each case with a complete example and what it costs.

# Your own key generator

A key generator decides how the values of a key are produced, for `Insert`, `BulkInsert` and `NewKey()`. Derive from `KeyGenerator<TKey>` and name it on the column:

<!-- compiled: Readme14 -->
```cs
public sealed class TicketKeys : KeyGenerator<string>
{
    public override string NewKey(ColumnDescriptor column)
        => "tck_" + Guid.CreateVersion7().ToString("N");
}

public class Ticket
{
    [Column(IsKey = true, KeyGenerator = typeof(TicketKeys), Length = 36)]
    public string Id { get; set; } = null!;
}
```

Keep the generated length within the column `Length`. Each database has its own instance of a generator. [Keys](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/keys.md#key-generators) has the rules: where the instance comes from, generators of other key types and typed ids.

# Upgrading from 7.0 to 7.1

No signature of 7.0 was removed or changed. Move every `cl2j.*` reference to 7.1.0 together. What can behave
differently:

- **SQL Server**: on a key or a `varchar` column, a string holding a character outside ASCII is now compared as
  `nvarchar`, so that it matches only its own row, and the index of the column may be scanned. Declare `nvarchar`
  a column whose values are often accented.
- `Exists(filter)` and `QuerySingle(filter)` ask for one row.
- **MySQL**: the driver moves to [MySqlConnector 3.1](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/providers/mysql.md#upgrading-to-71-mysqlconnector-31).

The [release notes](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/docs/releases/7.1.0.md) give the
whole list.

# Migrating to 7.0

7.0 removes the surface that 6.x offered twice, and breaks cleanly: no `[Obsolete]` shims, a removed member fails to compile. In short:

- Registration is the call on the container, `AddSqlServerDatabase`, `AddMySqlDatabase` or `AddPostgreSqlDatabase`, with named databases; the static registration and its state are gone.
- Entity operations are on the view of a table, `db.Table<T>()`; the string raw-SQL forms stay on `IDatabase`.
- Keys are declared with `IsKey`, `KeySource` and key generators.
- A connection for several operations is a session (`OpenSession`, `BeginTransaction`), and a connection or transaction that belongs to someone else goes through `Use(connection, transaction)`.
- Bulk insert streams its rows, and the three drivers move to a new major.
- Every package targets .NET 10 only.

The guide has a before and after for each change: [Migrating to 7.0](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/migrating-to-7.md).

# Migrating from cl2j.DataStore.Database-deprecated

The deprecated package stopped at 5.2.1. The two packages coexist (the namespaces are `cl2j.DataStore.Database` and `cl2j.Database`), so you can migrate one repository at a time.

The first thing that breaks is the driver:

| | Driver | `Encrypt` default |
|---|---|---|
| `cl2j.DataStore.Database-deprecated` | `System.Data.SqlClient` | `false` |
| `cl2j.Database.SqlServer` | `Microsoft.Data.SqlClient` 8.x | `true` (since 4.0) |

A connection string that sets neither works with the old package and fails with the new one against a server using a self-signed certificate:

```
A connection was successfully established with the server, but then an error occurred during
the login process. (provider: SSL Provider, error: 0 - The certificate chain was issued by an
authority that is not trusted.)
```

Add `TrustServerCertificate=True` in development (a server with a valid certificate needs nothing), or set `Encrypt` explicitly.

# Testing

`cl2j.Database.Tests` tests statement generation without a server. `cl2j.Database.IntegrationTests`, `cl2j.Database.MySql.IntegrationTests` and `cl2j.Database.PostgreSql.IntegrationTests` run against a real SQL Server, MySQL and PostgreSQL started with Testcontainers, so `dotnet test` needs Docker running; those tests fail rather than skip when it is not. See [CONTRIBUTING.md](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/CONTRIBUTING.md).

# Known limitations

- **Raw SQL parameters are `nvarchar`.** The library sends `varchar` where it knows the column: keys, and the filters of a table view on a column declared `varchar`. `QuerySingle<T>(sql, new { Id = id })` sends `nvarchar` and can turn an index seek on a `varchar` key into a scan: cast in the SQL (`WHERE Id = CAST(@id AS varchar(36))`), or send the value as an `AnsiString` ([Queries](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/queries.md#ansistring-a-varchar-parameter)). See [Filters, raw SQL and `varchar` columns](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/parameters-and-plan-cache.md#filters-raw-sql-and-varchar-columns).
- **Not annotated for Native AOT or trimming.** The readers no longer compile code at run time, but the library still reflects over entity properties. See [Native AOT and trimming](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/row-reader.md#native-aot-and-trimming).
- **Providers are not interchangeable.** SQL Server, MySQL and PostgreSQL differ in column types and in a few behaviours, and each provider page lists them. The schema is created from the class and never migrated; there are no joins, LINQ or change tracking. The full list of behaviours worth knowing is in [Edge cases](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/edge-cases.md).
