# Getting started

From an empty project to a working table, in four steps.

## 1. Install

```powershell
dotnet add package cl2j.Database
dotnet add package cl2j.Database.SqlServer
```

`cl2j.Database` is the abstraction (attributes, `IDatabase`, sessions and table views).
`cl2j.Database.SqlServer` is the provider, built on `Microsoft.Data.SqlClient`. Target framework:
`net10.0`.

## 2. Describe a table

A table is a plain class. Every public property with a getter is a column unless it carries
`[Ignore]`. See [Entities and attributes](entities-and-attributes.md).

<!-- compiled: GettingStarted1 -->
```cs
using cl2j.Database.DataAnnotations;

[Table("Customer")]
public class Customer
{
    [Column(Name = "Id", IsKey = true)]
    public int Id { get; set; }

    [Column(Name = "Name", Length = 100, Required = true)]
    public string Name { get; set; } = null!;

    [Column(Name = "Email", Length = 200)]
    public string? Email { get; set; }

    [Column(Name = "CreatedAt")]
    public DateTimeOffset CreatedAt { get; set; }
}
```

A single `int` key is an identity column: the server numbers it, and `Insert` writes the number onto the entity.
See [Keys](keys.md) for the other kinds.

## 3. Wire it up

Register the provider in the container, in one call. In an application that uses a host, `services` is
`builder.Services`:

<!-- compiled: GettingStarted2 -->
```cs
using cl2j.Database.Databases;
using cl2j.Database.SqlServer;
using Microsoft.Extensions.DependencyInjection;

services.AddSqlServerDatabase(o => o.ConnectionString = connectionString);
```

MySQL and PostgreSQL are the same with `AddMySqlDatabase` and `AddPostgreSqlDatabase`.

What `AddSqlServerDatabase` does:

| | |
|---|---|
| Command builder | Registers the SQL Server `ICommandBuilder`. |
| Options | Registers `DatabaseOptions` with the options system, configured by your delegate. |
| `IDatabase` | Registers `SqlServerDatabase` as a singleton, built from those options, the command builder and a logger. It opens a connection per call. |
| Logger | `ILoggerFactory.CreateLogger("cl2j.Database")` (`AddLogging()` is called for you), so the category `cl2j.Database` can be filtered in `Logging:LogLevel`. |
| Validation | **At host start**, a missing connection string, an undefined `TraceLevel`/`ExceptionLevel` or a negative `BulkInsertTimeout` stops the host with an `OptionsValidationException`, instead of failing at the first query. |

Two configurations can live side by side, each with its own name, options and logger (and even its own provider):

<!-- compiled: GettingStarted3 -->
```cs
services.AddSqlServerDatabase("orders", o => o.ConnectionString = connectionString);
services.AddPostgreSqlDatabase("reporting", o => o.ConnectionString = connectionString);
```

A class takes the one it needs with `[FromKeyedServices("reporting")] IDatabase reporting`.

### Without a host

Nothing requires a host. Build a container yourself:

<!-- compiled: GettingStarted4 -->
```cs
using cl2j.Database.Databases;
using cl2j.Database.SqlServer;
using Microsoft.Extensions.DependencyInjection;

var collection = new ServiceCollection();
collection.AddSqlServerDatabase(o => o.ConnectionString = connectionString);
using var provider = collection.BuildServiceProvider();

var db = provider.GetRequiredService<IDatabase>();
```

Without a host nothing validates at start; the same `OptionsValidationException` is thrown when `IDatabase` is
first resolved.

## 4. Use it

`Table<T>()` returns the view of one table; every operation on an entity is on it.

<!-- compiled: GettingStarted5 -->
```cs
var customers = database.Table<Customer>();
await customers.CreateTableIfRequired();

var customer = new Customer { Name = "Ada", Email = "ada@example.com", CreatedAt = DateTimeOffset.UtcNow };
await customers.Insert(customer);
// customer.Id is now the number the server gave it.

var again = await customers.QueryKeys([customer.Id]);
var byName = await customers.Query(new { Name = "Ada" });
var one = await customers.QuerySingle(new { Id = customer.Id });

customer.Email = null;
await customers.Update(customer);

await customers.DeleteKey(customer.Id);
```

Each call opens a connection, runs, and gives it back. To keep one connection for several calls, or to run them
in a transaction, open a [session](sessions.md).

## Things to know before you build on it

- **Nothing is compiled at run time.** The row-to-object readers are written at build time by a
  source generator that comes with the package; a type it cannot see gets a reader built from an
  expression tree on its first read. Up to 6.6.x the reader was compiled with Roslyn on the first
  read and `Microsoft.CodeAnalysis.CSharp` had to be deployed
  ([#42](https://github.com/CL2J-Technologies/dotnet-toolkit/issues/42)). See
  [How rows are read](row-reader.md).
- **Entity types need a public parameterless constructor and public setters.** They may be
  `internal` since 6.7.0.
- **Every operation is on a table view or a session.** `database.Table<T>()` has the entity operations, including
  bulk insert and the schema operations; `OpenSession` and `BeginTransaction` keep one connection for several
  calls. See [Transactions](transactions.md), [Bulk insert](bulk-insert.md) and [Schema](schema.md).

## Next

[Entities and attributes](entities-and-attributes.md), [Keys](keys.md), [Queries](queries.md),
[Insert, update and delete](insert-update-delete.md).

Coming from 6.x: [Migrating to 7.0](migrating-to-7.md).
