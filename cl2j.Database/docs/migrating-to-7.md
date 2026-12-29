# Migrating to 7.0

7.0 keeps one way to do each thing. Everything an application did with a `DbConnection` extension, with the
entity members of `IDatabase` or with the static registration now goes through the injected `IDatabase`,
a session it opens, or the table view `db.Table<T>()`. 7.0 breaks cleanly: nothing is marked `[Obsolete]`
and nothing forwards to the new member. A call written against a removed member fails to compile, and the
few calls that still compile against another member are listed in [Calls that still compile](#calls-that-still-compile).

Snippets marked **6.x** are text only. The other snippets are compiled by the tests of the library
(`DocumentationSamplesTests`), and run there where they need no server. Add `using cl2j.Database;` for
`Table<T>()`, and the namespace of each type you use (`cl2j.Database.Keys`, `cl2j.Database.Databases`, ...).

## The order that works

Build after each step: the compiler lists what is left.

1. [Packages and target framework](#1-packages-and-target-framework).
2. [Wiring](#2-wiring): one registration call per database, no static state.
3. [Entity calls](#3-entity-calls-move-to-the-table-view): `db.Insert(x)` becomes `db.Table<T>().Insert(x)`.
4. [Keys](#4-keys): `KeyType` becomes `IsKey`, `KeySource` and key generators.
5. [Connections](#5-connections-become-sessions): `CreateConnection` and the `DbConnection` extensions become sessions and `Use`.
6. [Raw SQL](#6-raw-sql): nothing to change; two things to adopt.
7. [Bulk insert](#7-bulk-insert): what the streaming write changed.
8. [Testing and fakes](#8-testing-and-fakes).
9. [Drivers](#9-drivers): SqlClient 8, Npgsql 11, MySqlConnector 3.
10. [Writing or extending a provider](#10-writing-or-extending-a-provider).
11. [Smaller changes](#11-smaller-changes).

## 1. Packages and target framework

| What changes | What to do |
|---|---|
| Every package targets `net10.0` only. | An application on .NET 8 or 9 (out of support since 2026-11-10) stays on 6.x. |
| `cl2j.Database` no longer depends on `Microsoft.Extensions.Hosting.Abstractions`. Only `UseDatabase(IHost)` used it, and that is removed. | A project that used the `IHost` types through this package references `Microsoft.Extensions.Hosting` itself. |
| `cl2j.Database` depends on `Microsoft.Extensions.Logging` 11.x, up from 10.x. | Keep the application's own `Microsoft.Extensions.*` packages at 11 or later: NuGet reports a package downgrade otherwise. |
| Every `cl2j.*` package moves to 7.0 together. | `cl2j.Database` 7.0 needs `cl2j.Tooling` 7.0 or later, and each provider package needs `cl2j.Database` 7.0. A project that moves only `cl2j.Database*` and keeps another `cl2j.*` package at 6.x (`cl2j.Tooling` pinned directly, for one) fails restore with `NU1605`, a package downgrade. Move every `cl2j.*` reference of the solution in one change, and read the `NU1605` messages for the dependencies the other packages of the family need in turn. |
| Dependabot opens one pull request for each package. | Each one fails restore with `NU1605` for the same reason, since no package of the family can move alone. Group the family in `.github/dependabot.yml`, shown below. |
| `Microsoft.Data.SqlClient` 8 needs `System.Security.Cryptography.Pkcs` 10.0.15 or later. | A project that pins an older `System.Security.Cryptography.Pkcs` (to lift a vulnerability of the 6.x driver, for instance) fails restore with `NU1605`: remove the pin, or raise it to 10.0.15 or later. |
| The three drivers move to a new major. | See [Drivers](#9-drivers). |
| `cl2j.Database.PostgreSql` now has a package page of its own, like the SQL Server and MySQL ones. | Nothing. |

A Dependabot group that moves the family in one pull request:

```yaml
updates:
  - package-ecosystem: nuget
    directory: "/"
    schedule:
      interval: weekly
    groups:
      cl2j:
        patterns:
          - "cl2j.*"
```

## 2. Wiring

6.x had three ways to set up a database. Two of them were static and are gone:

| 6.x | 7.0 |
|---|---|
| `SqlServer.Register()`, `MySql.Register()`, `PostgreSql.Register()` | Nothing to call. The registration below carries its own command builder. |
| `host.UseDatabase()`, `serviceProvider.UseDatabase()` | Nothing to call after the host is built. |
| `services.AddDatabase(o => ...)` | `services.AddSqlServerDatabase(o => ...)` (or `AddMySqlDatabase`, `AddPostgreSqlDatabase`): the call that registers `IDatabase`. `AddDatabase` is removed, so a 6.x call fails to compile. The lambda moves to the provider call and sets the same `DatabaseOptions`; the `register` callback it took (an `Action<IServiceCollection>`) is gone: register your own services on the collection yourself. |
| `new SqlServerDatabase(connectionString, options, logger)` and the MySQL and PostgreSQL equivalents | Resolve the registered `IDatabase`, or pass the command builder yourself, as below. |
| `AddSqlServerDatabase(o => ..., identifierGenerator)` and the MySQL and PostgreSQL equivalents | The parameter is gone: see [Keys](#4-keys). |
| `CommandBuilderFactory.Register`, `GetCommandBuilder` | The type is gone. A database owns its command builder. |
| `ConnectionExtensions.Logger`, `ConnectionExtensions.DatabaseOptions`, `connection.GetDatabaseOptions()` (the static `DatabaseConnectionContext`) | Gone. The options and the logger are those of the database: `DatabaseOptions` of its registration, the `cl2j.Database` category of the container's `ILoggerFactory`. |

The most common 6.x wiring used all four, in this order:

<!-- 6.x, text only -->
```csharp
SqlServer.Register();                                                                  // the static registration of the provider
builder.Services.AddDatabase(o => o.ConnectionString = connectionString);              // the options
builder.Services.AddSingleton<IDatabase>(sp => new SqlServerDatabase(connectionString, options, logger));   // the database, by hand
var app = builder.Build();
app.UseDatabase();                                                                     // reads the registry
```

7.0, one call that replaces the four, and nothing to do after the host is built:

<!-- compiled: Wiring -->
```csharp
services.AddSqlServerDatabase(o => o.ConnectionString = connectionString);   // AddMySqlDatabase and AddPostgreSqlDatabase are the same
```

Nothing is process-wide any more. In 6.x an operation on a connection the database had not opened fell back
to a static registry, so the table mapping, type handlers and entity configuration of another database could
apply to it. In 7.0 every operation takes the command builder, options and logger of the database or
session that runs it.

A database built by hand takes its command builder as the fourth argument:

<!-- compiled: HandBuilt -->
```csharp
var database = new SqlServerDatabase(connectionString, options, logger, new SqlServerCommandBuilder());
```

A database built this way knows nothing of the `Entity<T>`, `Conventions` and type-handler configuration, which
belongs to the registration. Prefer the registration.

### Named databases and read replicas

A name makes a database a keyed service, and a read replica is a second named database with its own
connection string. The providers can be mixed.

<!-- compiled: NamedDatabases -->
```csharp
services.AddSqlServerDatabase(o => o.ConnectionString = primaryConnectionString);
services.AddSqlServerDatabase("replica", o => o.ConnectionString = replicaConnectionString);
services.AddPostgreSqlDatabase("reporting", o => o.ConnectionString = reportingConnectionString);
```

<!-- compiled: InjectedDatabases -->
```csharp
public sealed class ReportService(IDatabase primary, [FromKeyedServices("replica")] IDatabase replica)
{
    public Task<List<Order>> Recent() => replica.Query<Order>("SELECT TOP 20 * FROM [Order] ORDER BY [Id] DESC");

    public Task Save(Order order) => primary.Table<Order>().Insert(order);
}
```

A name can be used once, and a named registration does not provide the unnamed `IDatabase`. Each database keeps
its own options (`IOptionsMonitor<DatabaseOptions>.Get("replica")`), logger and command builder.

### A shared library that references no provider package

Such a library references `cl2j.Database` only. It takes `IDatabase` by injection and never chooses a provider: the
application registers the database, with `AddSqlServerDatabase` or its siblings. What the library configures (table
names, `Entity<T>`, conventions, type handlers) hangs on `IDatabaseBuilder`, which `cl2j.Database` declares, and
`builder.Name` says which database to resolve: `null` for the default one, else the key of a named one.
`AddDatabaseProvider` is for a provider package, not for this.

<!-- compiled: SharedLibrary -->
```csharp
public sealed class OrderReader(IDatabase database)
{
    public Task<List<Order>> All() => database.Table<Order>().Query();
}

public static class OrderingRegistration
{
    public static IDatabaseBuilder AddOrdering(this IDatabaseBuilder builder)
    {
        var name = builder.Name;
        builder.MapTable<Order>("Orders", "sales");
        builder.Services.AddSingleton(provider => new OrderReader(name is null
            ? provider.GetRequiredService<IDatabase>()
            : provider.GetRequiredKeyedService<IDatabase>(name)));
        return builder;
    }
}
```

The application, which references the provider, chains it on its registration:

<!-- compiled: SharedLibraryHost -->
```csharp
services.AddSqlServerDatabase("orders", o => o.ConnectionString = connectionString).AddOrdering();
```

A class of the library that always wants one name can ask for it directly, with
`[FromKeyedServices("orders")] IDatabase database`.

### A host that never uses a database

The options are validated when the host starts, and a registration with no `ConnectionString`, named or not, stops the host with an
`OptionsValidationException` that names the database. 6.x failed at the first query, so a test host that never touched a
database started anyway; in 7.0 it needs a placeholder, which nothing connects to until a query runs. Set it after the
registration, and the connection string of the real one wins when there is one:

<!-- compiled: PlaceholderConnectionString -->
```csharp
services.PostConfigure<DatabaseOptions>("orders", o => o.ConnectionString ??= "Server=localhost;Database=unused");
```

### Options that come from the configuration

A registration that has to read the configuration of the application, such as a replica whose connection string
may or may not be set, does not have to decide when it is called: a lambda that takes the `IServiceProvider` first
sets the options with the services of the application. It runs once for each database, when its options are first
needed: at host start, where they are validated, else when the database is first resolved. Every provider has it, named
and unnamed, and so does the form that registers a derived command builder (`AddSqlServerDatabase<TBuilder>(...)` and
its MySQL and PostgreSQL equivalents).

Options are validated at start and a connection string is required, so a replica that is not configured reads the
primary's:

<!-- compiled: ReplicaFromConfiguration -->
```csharp
services.AddSqlServerDatabase((provider, o) => o.ConnectionString = provider.GetRequiredService<IConfiguration>().GetConnectionString("Primary"));
services.AddSqlServerDatabase("replica", (provider, o) =>
{
    var configuration = provider.GetRequiredService<IConfiguration>();
    o.ConnectionString = configuration.GetConnectionString("Replica") ?? configuration.GetConnectionString("Primary");
});
```

## 3. Entity calls move to the table view

The entity members of `IDatabase` are removed: `Insert<T>`, `Update<T>`, `Update<T, TValue>`, `DeleteKey<T>`,
`Query<T>()`, `Query<T>(filter)`, `QuerySingle<T>(filter)`, `QueryStream<T>()` (the entity forms), `QueryKeys<T>`,
`Exists<T>`, `NewKey<T>` and `BuildSelectStatement<T>`. Each is on the view of the table.

| 6.x on `IDatabase` | 7.0 |
|---|---|
| `db.Insert(x)` | `db.Table<T>().Insert(x)` |
| `db.Update(x)` | `db.Table<T>().Update(x)` |
| `db.Update(x, "Column", value)` | `db.Table<T>().UpdateColumn(x, "Column", value)` |
| `db.DeleteKey<T>(key)` | `db.Table<T>().DeleteKey(key)` |
| `db.Query<T>()` | `db.Table<T>().Query()` |
| `db.Query<T>(new { ... })` | `db.Table<T>().Query(new { ... })` |
| `db.QuerySingle<T>(new { ... })` | `db.Table<T>().QuerySingle(new { ... })` |
| `db.QueryStream<T>(token)`, `db.QueryStream<T>(new { ... }, token)` | `db.Table<T>().QueryStream(token)`, `db.Table<T>().QueryStream(new { ... }, token)` |
| `db.QueryKeys<T>(keys)` | `db.Table<T>().QueryKeys(keys)` |
| `db.Exists<T>(new { ... })` | `db.Table<T>().Exists(new { ... })` |
| `db.NewKey<T>()` | `db.Table<T>().NewKey()`, or `NewKey<TKey>()` for a key that is not a string |
| `db.BuildSelectStatement<T>(sql)` | `await db.Table<T>().BuildSelectStatement(sql)` |
| `db.Table<T>()`, `db.Table<T>(name, schema)` | Unchanged. |

<!-- 6.x, text only -->
```csharp
await database.Insert(order);
await database.Update(order);
await database.Update(order, "Total", 12m);
await database.DeleteKey<Order>(order.Id);
var all = await database.Query<Order>();
var some = await database.Query<Order>(new { Total = 12m });
var one = await database.QuerySingle<Order>(new { Id = order.Id });
var byKeys = await database.QueryKeys<Order>([order.Id]);
var there = await database.Exists<Order>(new { Id = order.Id });
var key = await database.NewKey<Invoice>();
var select = await database.BuildSelectStatement<Order>("WHERE [Total] > @min");
await foreach (var row in database.QueryStream<Order>(new { Total = 12m }))
    Console.WriteLine(row.Id);
```

7.0:

<!-- compiled: EntityCalls -->
```csharp
await database.Table<Order>().Insert(order);
await database.Table<Order>().Update(order);
await database.Table<Order>().UpdateColumn(order, "Total", 12m);
await database.Table<Order>().DeleteKey(order.Id);
var all = await database.Table<Order>().Query();
var some = await database.Table<Order>().Query(new { Total = 12m });
var one = await database.Table<Order>().QuerySingle(new { Id = order.Id });
var byKeys = await database.Table<Order>().QueryKeys([order.Id]);
var there = await database.Table<Order>().Exists(new { Id = order.Id });
var key = await database.Table<Invoice>().NewKey();
var select = await database.Table<Order>().BuildSelectStatement("WHERE [Total] > @min");
await foreach (var row in database.Table<Order>().QueryStream(new { Total = 12m }))
    Console.WriteLine(row.Id);
```

What is different, besides the call:

- **`Insert` returns what the server gave back, not the entity.** The view returns `object?` (the identity, when
  the provider reads one back). The keys a key generator makes and the identity are written onto the entity
  you passed, so `var saved = await db.Insert(x)` becomes `await db.Table<T>().Insert(x)` and `x` is the saved
  entity. `Insert<TOut>(x)` gives the server's value as a `TOut`.
- **`Update`, `Delete` and `DeleteKey` return the number of rows changed, as an `int`.** 6.x boxed it in an `object?`
  on the view, and `db.Update(x)` returned the entity. Code that kept the result as an `object?` keeps compiling; code
  that cast it (`(int)(await view.Update(x))!`) drops the cast, and a fake of `IDatabaseTable<T>` returns
  `Task<int>` from the three. `UpdateColumn` returns nothing, as before.
- **A filter value is bound as the column it filters on.** `Query`, `QuerySingle`, `QueryStream` and `Exists` take
  the type, the length and the type handler of the column the property names, not those of your object. A `string` of
  ASCII characters on a key that is not declared Unicode, or on a column declared `varchar`, `char` or `text`, is sent as
  `varchar`, so the index is used; any other string is sent as `nvarchar`. What `Insert` and `Update` write to a column that is no key is
  sent as before. See
  [Filters, raw SQL and `varchar` columns](parameters-and-plan-cache.md#filters-raw-sql-and-varchar-columns).
- **`QueryKeys` takes `IEnumerable<object>`.** A `string[]` or a `List<string>` passes as it is; keys that
  are `int`, `long` or `Guid` need `keys.Cast<object>()`.
- **`BuildSelectStatement` is asynchronous** on the view (it was `Task<string>` on `IDatabase`, but a plain
  `string` on a `DbConnection`).
- **Another table of the same type** takes a name and a schema; `MapTable<T>` still sets the table of a type for
  one database.

<!-- compiled: AnotherTable -->
```csharp
var archived = await database.Table<Order>("OrderArchive", "sales").Query();
```

- **The type of the view is `IDatabaseTable<T>`.** `DatabaseTable<T>` is internal. Code that names the type, in a
  field or a parameter, names `IDatabaseTable<T>`; the call sites above do not change.
- **`IDatabase` and `IDatabaseSession` now carry `Table<T>()` and `Table<T>(string name, string? schema = null)`
  as members.** The `Table<T>` extension methods are removed. A class that implements `IDatabase` or
  `IDatabaseSession` directly (a decorator, a fake) must implement them: see [Testing and fakes](#8-testing-and-fakes).

What stays on `IDatabase` and on a session: the raw-SQL forms `Query<T>(sql, param, token)`, `QuerySingle<T>(sql, param, token)`,
`QueryStream<T>(sql, param, token)` and `Execute(sql, param, token)`, `Sql($"...")`, `OpenSession`, `BeginTransaction` and
`Use`. `db.QueryStream<T>()` and `db.QueryStream<T>(token)` no longer compile.
`db.QueryStream<T>(default)` does compile, and binds to the raw-SQL overload with a `null` text: it throws an
`ArgumentNullException` naming `sql` when the stream is first enumerated.

## 4. Keys

`KeyType` and the `[Column]` member that went with it, `Key`, are removed. `KeyPrefix` stays, with one change you
will not see in a compiler: [its keys are time-ordered now](#a-generated-string-key-with-a-prefix). A key now answers
two separate questions: is the column a key (`IsKey`), and who supplies its value (`KeySource`: the server, a
key generator, or the caller). [Keys](keys.md) has the whole model; this is the translation.

| 6.x | 7.0 |
|---|---|
| `Key = KeyType.Key` | `IsKey = true`. The source follows from the type as before: a single `int`, `long` or `Guid` is supplied by the server, any other single key by the caller, each part of a composite key by the caller. |
| `Key = KeyType.AutoGeneratedKey`, `KeyPrefix = "ord_"` | Drop `Key = ...` and **keep `KeyPrefix = "ord_"`**: it makes the column a generated key. **Warning: the keys are time-ordered now, not random.** Add `KeyOrdering = KeyOrdering.Random` for the 6.x keys, or accept time-ordered ones, whose first digits after the prefix are not unique. See [A generated string key with a prefix](#a-generated-string-key-with-a-prefix). |
| `Key = KeyType.SelfGeneratedKey`, `KeyPrefix = "inv_"` | `KeySource = KeySource.Caller`, with `KeyPrefix = "inv_"` kept (the same warning about the ordering), or a generator named on the attribute, for `NewKey`. See [A key the caller supplies](#a-key-the-caller-supplies) for how the column is read and created. |
| `Key = KeyType.None` | Remove it. An entity with no declared key still takes a property named `Id`. |
| An `IIdentifierGenerator` given to the registration | One `KeyGenerator<TKey>` for each key that needs one. |
| `ColumnDescriptor.ColumnAtribute` | `ColumnDescriptor.ColumnAttribute` (the spelling is fixed, with no shim). |

A plain key:

<!-- 6.x, text only -->
```csharp
[Column(Name = "Id", Key = KeyType.Key, Length = 36)]
public string Id { get; set; } = null!;
```

<!-- compiled: PlainKey -->
```csharp
[Column(Name = "Id", IsKey = true, Length = 36)]
public string Id { get; set; } = null!;
```

### A generated string key with a prefix

<!-- 6.x, text only -->
```csharp
[Column(Name = "Id", Key = KeyType.AutoGeneratedKey, Length = 40, KeyPrefix = "ord_")]
public string Id { get; set; } = null!;
```

`KeyPrefix` is still on `[Column]` and still makes the key: the prefix and 32 hexadecimal digits, generated by
`Insert` and `BulkInsert`. Drop `Key = KeyType.AutoGeneratedKey` (`KeyPrefix` alone makes the column a generated
key) and keep the rest. The prefix and the digits have to fit `Length`, which 6.x never checked: it is now refused when
the table is described.

> **Warning: a silent change. An entity that keeps `KeyPrefix = "..."` and adds no `KeyOrdering` now gets
> time-ordered keys, not random ones.** It compiles, runs and passes a test that only checks the shape, and its keys
> are made from a version 7 `Guid`. 6.x made them from a random one.
>
> - For a like-for-like migration, add `KeyOrdering = KeyOrdering.Random`: the same prefix, the same 32 digits, the
>   same length, as 6.x made them.
> - With the default, `KeyOrdering.TimeOrdered`, the first digits after the prefix are **not unique**: they are the
>   time, so the keys made in the same moment share them. An application that shows the first digits of a key as a
>   short reference gets duplicates. Check for one before keeping the default.

<!-- compiled: PrefixedKeyOnTheAttribute -->
```csharp
using cl2j.Database.Keys;

[Column(Name = "Id", KeyPrefix = "prc_", KeyOrdering = KeyOrdering.Random, Length = 40)]
public string Id { get; set; } = null!;
```

**In code**, the same on the registration, which replaces the whole key declaration of the property's attribute (the
property can then carry no key attribute at all):

<!-- compiled: GeneratedKeyInCode -->
```csharp
using cl2j.Database.Configuration;
using cl2j.Database.Keys;

services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
    .Entity<Order>(e => e.Key(x => x.Id).Prefixed("ord_", KeyOrdering.Random));
```

A `PrefixedStringKeyGenerator` given to `Generated` is the same key. For a prefix chosen at run time, or another
shape of key, **name a generator on the attribute** with `KeyGenerator = typeof(X)`, where `X` is a class of the
application that derives from `KeyGenerator<string>` and has a public parameterless constructor. It can wrap the
built-in generator:

<!-- compiled: ShipmentKeys -->
```csharp
using cl2j.Database.Descriptors;
using cl2j.Database.Keys;

public sealed class ShipmentKeys : KeyGenerator<string>
{
    private readonly PrefixedStringKeyGenerator prefixed = new("shp_");

    public override string NewKey(ColumnDescriptor column) => prefixed.NewKey(column);
}
```

<!-- compiled: GeneratedKeyOnTheAttribute -->
```csharp
[Column(Name = "Id", IsKey = true, KeyGenerator = typeof(ShipmentKeys), Length = 40)]
public string Id { get; set; } = null!;
```

A `KeyGenerator` on its own makes the column a key whose source is the generator. The generator is made with its
parameterless constructor, once for each database and generator type; it is never taken from the container.

What changes in the values:

- **A prefixed string key is time-ordered unless you say otherwise.** In 6.x a key generated for
  `AutoGeneratedKey` was the prefix and `Guid.NewGuid().ToString("N")`: a random `Guid`. With `KeyOrdering.Random`
  (on the attribute, or `Prefixed("ord_", KeyOrdering.Random)` in code) you get exactly that. Without it, the default
  `KeyOrdering.TimeOrdered` writes the same shape, the prefix and 32 hexadecimal digits, from `Guid.CreateVersion7()`,
  so the length is unchanged and the column `Length` does not move, but the digits are no longer random: their first
  part is the time the key was made, **so they are not unique on their own**, and the keys sort in the order they were
  made. A prefixed string key is text on every server, so its new rows then land at the end of the primary key's
  index. This is about string keys: a `Guid` key is another matter on SQL Server (see [Keys](keys.md)).
- **A generator replaces the value set before the insert**, as `AutoGeneratedKey` did.
- **A generator that returns `null` throws a `DatabaseException`** naming the generator and the property, where
  a custom `IIdentifierGenerator` returning `null` made `NewKey<T>()` return `null`.
- **A generator whose key type does not fit the column is refused when the table is described**, with a
  `DatabaseException` naming the property and the generator (at host start for an entity configured with `Entity<T>`,
  else at the first use of the table). 6.x failed later, at insert, with an `ArgumentException`: a table that
  was never inserted into never showed it.

### A key the caller supplies

<!-- 6.x, text only -->
```csharp
[Column(Name = "Id", Key = KeyType.SelfGeneratedKey, Length = 40, KeyPrefix = "inv_")]
public string Id { get; set; } = null!;

var invoice = new Invoice { Id = await database.NewKey<Invoice>() };
```

<!-- compiled: CallerKey -->
```csharp
using cl2j.Database.DataAnnotations;
using cl2j.Database.Keys;

[Column(Name = "Id", KeySource = KeySource.Caller, KeyGenerator = typeof(InvoiceKeys), Length = 40)]
public string Id { get; set; } = null!;
```

`InvoiceKeys` is a `KeyGenerator<string>` like `ShipmentKeys`, with the prefix `"inv_"`.

<!-- compiled: CallerKeyUse -->
```csharp
var invoice = new Invoice { Id = await database.Table<Invoice>().NewKey(), Total = 10m };   // known before the insert
await database.Table<Invoice>().Insert(invoice);
```

`SelfGeneratedKey` on an `int`, a `long` or a `Guid` meant "the caller supplies it", but the table was created with an
identity column or a server default. 7.0 creates it as it says: a `NOT NULL` column and a primary key constraint.

| Provider | 6.x | 7.0 |
|---|---|---|
| SQL Server | `[Id] int IDENTITY(1,1) PRIMARY KEY` | `[Id] int NOT NULL` + `,CONSTRAINT [PK_Table] PRIMARY KEY ([Id])` |
| MySQL | `` `Id` int AUTO_INCREMENT PRIMARY KEY `` | `` `Id` int NOT NULL `` + `` ,CONSTRAINT `PK_Table` PRIMARY KEY (`Id`) `` |
| PostgreSQL | `"Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY` | `"Id" integer NOT NULL` + `,CONSTRAINT "PK_Table" PRIMARY KEY ("Id")` |

**How the column is read changes with it.** A 6.x `SelfGeneratedKey` on an `int`, a `long` or a `Guid` was read as
optional: a `NULL` in the column came back as `0` or `Guid.Empty`. The 7.0 declaration, `IsKey = true` with
`KeySource = KeySource.Caller` and no generator, is read strictly like any key: a `NULL` in the column throws. A key
that names a generator (`KeyGenerator`, with or without `KeySource.Caller`) is still read as optional, as a 6.x
`SelfGeneratedKey` was. Nothing changes for a table whose key column was never null.

A table created by 6.x keeps its identity column or default: only a table created from now on is plain. Raw SQL that
inserts into a new such table without the key column now fails instead of receiving a server value. The same holds
for a non-string `AutoGeneratedKey`, which failed at insert in 6.x anyway.

### A generator of your own

Replace an `IIdentifierGenerator` that produced anything but a prefixed string with a `KeyGenerator<TKey>` of the
type of the key, and name it on the attribute or in code:

<!-- compiled: SnowflakeKeys -->
```csharp
using cl2j.Database.Descriptors;
using cl2j.Database.Keys;

public sealed class SnowflakeKeys : KeyGenerator<long>
{
    private long last;

    public override long NewKey(ColumnDescriptor column) => Interlocked.Increment(ref last);
}
```

<!-- compiled: CustomGeneratorKey -->
```csharp
[Column(Name = "Id", IsKey = true, KeyGenerator = typeof(SnowflakeKeys))]
public long Id { get; set; }
```

A generator that needs services, or a value only the container knows, is named in code instead. It is resolved from
the service provider of the database when the database is created, and kept:

<!-- compiled: GeneratedFromTheContainer -->
```csharp
services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
    .Entity<Ledger>(e => e.Key(x => x.Id).Generated<SnowflakeKeys>());
```

One generator type named both on an attribute and in code gives two instances on one database, one for each route.
For a generator whose values must be unique across entities, use one route.

### Smaller key changes

- A `KeySource` or a `KeyGenerator` on a `[Column]` makes the column a key without `IsKey`; either one alone turns
  the `Id` convention off.
- A required key is `NOT NULL` once. 6.x wrote it twice for a required `string` key, which SQL Server refused.
- `NewKey<TKey>()` makes the key in memory and opens no connection on a database built with a command builder, which
  is every database the registration builds.
- A key of a type of your own follows the stored type of its type handler, as before.
- `CommandBuilderHelpers.IsSuppliedByTheServer(column)` and `IsIdentity(column)` are removed: see
  [Writing or extending a provider](#10-writing-or-extending-a-provider).

## 5. Connections become sessions

`IDatabase.CreateConnection()` is removed, and so is every operation extension on `DbConnection`. A connection for
another library now comes from a session, so it is always paired with the owner that closes it and the transaction
it runs in. A connection that another library opened is handed to `db.Use(connection, transaction)`.

| 6.x | 7.0 |
|---|---|
| `await using var connection = await db.CreateConnection();` | `await using var session = await db.OpenSession();`, and `session.Connection` where you need the `DbConnection` |
| `connection.BeginTransaction()` then `connection.Insert(x, token, transaction)` | `await using var tx = await db.BeginTransaction();` then `tx.Table<T>().Insert(x)` and `await tx.Commit()` |
| `new SqlConnection(...)` then `connection.Query<T>(...)` | `db.Use(connection, transaction)` then `session.Query<T>(...)` |
| `connection.Table<T>(transaction)` | `db.Use(connection, transaction).Table<T>()` |
| `connection.Query<T>(sql, param)`, `QuerySingle<T>(sql, param)`, `QueryStream<T>(sql, param)`, `Execute(sql, param)` | The same four on the session. |
| `connection.Insert(x)`, `Insert<TIn, TOut>(x)`, `Update(x)`, `UpdateColumn(x, ...)`, `Delete(x)`, `DeleteKey<T>(key)` | `session.Table<T>().Insert(x)`, `Insert<TOut>(x)`, `Update(x)`, `UpdateColumn(x, ...)`, `Delete(x)`, `DeleteKey(key)` |
| `connection.Query<T>(filter)`, `QuerySingle<T>(filter)`, `QueryKey<T>(key)`, `QueryKeys<T>(keys)`, `QueryStream<T>(filter)` | `session.Table<T>().Query(filter)`, `QuerySingle(filter)`, `QueryKey(key)`, `QueryKeys(keys)`, `QueryStream(filter)` |
| `connection.TableExists<T>()`, `CreateTable<T>()`, `CreateTableIfRequired<T>()`, `DropTable<T>()`, `DropTableIfExists<T>()` | The same names on `session.Table<T>()` |
| `connection.BulkInsert(items)` | `session.Table<T>().BulkInsert(items)` |
| `connection.NewKey<T>()`, `connection.BuildSelectStatement<T>(sql)` (synchronous) | `session.Table<T>().NewKey()`, `await session.Table<T>().BuildSelectStatement(sql)` |
| `connection.CreateTable(type)`, `DropTable(type)`, `DropTableIfExists(type)`, `TableExists(type)` | No non-generic form: `Table<T>()` is generic. Keep a list of calls, as below. |

Operations on `IDatabase` itself still open and close a pooled connection for each call. A session keeps one
connection for all its operations. `Table<T>()` on a session runs on the session's connection, in its transaction.

<!-- compiled: OpenASession -->
```csharp
await using var session = await database.OpenSession();
var big = await session.Query<Order>("SELECT * FROM [Order] WHERE [Total] > @min", new { min = 10m });
await session.Table<Order>().Insert(order);
var connection = session.Connection;   // for the library that wants a DbConnection
```

<!-- compiled: ATransaction -->
```csharp
await using var transaction = await database.BeginTransaction();
await transaction.Table<Order>().Insert(order);
await transaction.Execute("UPDATE [Customer] SET [Balance] = [Balance] - @total WHERE [Id] = @customerId", new { total = order.Total, customerId });
await transaction.Commit();
```

Disposing a transaction session without `Commit` rolls back.

**An ambient `TransactionScope` still works.** The calls made on `IDatabase` inside it, `Table<T>()` and raw SQL, run in the
transaction of the scope, and are rolled back when the scope is disposed without `Complete`. The library does
nothing for it: the driver enlists the connection each call opens. Create the scope with
`TransactionScopeAsyncFlowOption.Enabled`, or an `await` loses it. A `BulkInsert` inside a scope is the exception:
see [Bulk insert](bulk-insert.md#failures-and-cancellation).

<!-- compiled: AmbientScope -->
```csharp
using var scope = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled);
await database.Table<Order>().Insert(order);
await database.Execute("UPDATE [Customer] SET [Balance] = [Balance] - @total WHERE [Id] = @customerId", new { total = order.Total, customerId });
scope.Complete();
```

<!-- compiled: UseAConnection -->
```csharp
await using var session = database.Use(connection, transaction);
await session.Table<Order>().Insert(order);
```

<!-- compiled: Schema -->
```csharp
await using var session = await database.OpenSession();
await session.Table<Order>().CreateTableIfRequired();
var exists = await session.Table<Order>().TableExists();
await session.Table<Order>("OrderArchive", "sales").DropTableIfExists();
```

Where a `Type` chose the table at run time, keep the generic calls in a list:

<!-- compiled: TablesToCreate -->
```csharp
Func<IDatabaseSession, Task>[] creators =
[
    s => s.Table<Order>().CreateTableIfRequired(),
    s => s.Table<Customer>().CreateTableIfRequired(),
];
foreach (var create in creators)
    await create(session);
```

The whole of sessions, ownership included, is in [Sessions](sessions.md). Three behaviours differ from the old
operations, and each can surface in an application that worked on 6.x:

1. **A session never reopens a closed connection.** The `DbConnection` operations opened a closed connection and
   left it open. A session from `Use` or `OpenSession` does not: if the connection is closed, here or by another
   library, the next operation throws a `DatabaseException` and the connection stays closed. Open it before `Use`.

<!-- compiled: ClosedConnection -->
```csharp
await using var session = database.Use(connection);
await connection.CloseAsync();
await session.Table<Order>().Query();   // DatabaseException: the session never reopens a closed connection
```

2. **`Use` refuses a transaction of another connection with an `ArgumentException`**, on SQL Server, MySQL and
   PostgreSQL alike. The old operation failed with a `DatabaseException` when it ran. `Use` also refuses, with an
   `ArgumentException`, a connection the command builder of the database does not support.

<!-- compiled: AnotherConnectionsTransaction -->
```csharp
await using var session = database.Use(connection, transactionOfAnotherConnection);   // ArgumentException, as soon as Use is called
```

3. **A connection another library opened is never closed, committed or rolled back by the session** that `Use`
   made over it. Only a session from `OpenSession` or `BeginTransaction` owns its connection.

A session whose transaction was ended behind its back fails the next operation with a `DatabaseException`, and a
disposed session throws `ObjectDisposedException`. `Commit` and `Rollback` on a `Use` session are refused with an
`InvalidOperationException`.

An application can also notice, after the removal, that a `connection.Query<T>(...)` written against another
package that has `DbConnection` extensions of the same names now binds to that package.

## 6. Raw SQL

`Query<T>(sql, param)`, `QuerySingle<T>(sql, param)`, `QueryStream<T>(sql, param)` and `Execute(sql, param)` still work
on `IDatabase` and on a session, and `Query<T>($"... {value}")` is still a plain `string`: the text is
never turned into parameters behind your back. 7.0 adds two things you can adopt one query at a time:

- `db.Sql($"...")` is a distinct entry that turns every interpolated value into a parameter.
- `AnsiString` sends a raw-SQL string parameter as `varchar`, so a `varchar` key keeps its index seek where the
  default `nvarchar` parameter turns it into a scan.

<!-- compiled: RawSql -->
```csharp
var orders = await database.Query<Order>("SELECT * FROM [Order] WHERE [Total] > @min", new { min = 10m });   // unchanged
var cheap = await database.Sql($"SELECT * FROM [Order] WHERE [Total] < {max}").Query<Order>();               // new: every hole is a parameter
var part = await database.Query<Part>("SELECT * FROM [Part] WHERE [Code] = @code", new { code = new AnsiString(code) });   // new: sent as varchar
```

A helper that wrapped key parameters to get `varchar` can be replaced by `AnsiString`. See [Queries](queries.md) for what
`Sql(...)` refuses.

**`Query`, `QuerySingle` and `Execute` of a database take a `CancellationToken`.** 6.x:
`Execute(string sql, object? param = null)`, with no token on `Query<T>`, `QuerySingle<T>` and `Execute` of `IDatabase`
(a session, `QueryStream` and the table operations already had one). 7.0: `CancellationToken cancellationToken = default`
as the last parameter of the three, so a call that passes no token compiles and runs as before. A cancelled token stops
the call before it opens a connection, a token cancelled on the way stops it, and the cancellation is not logged as a
failure of the database. A class that implements `IDatabase` adds the parameter to the three members: see
[Testing and fakes](#8-testing-and-fakes). No existing call binds to another member: the token is a new last
parameter, and a call that already passed a third positional argument did not compile.

**A `null` text is refused.** `Query<T>(null, ...)`, `QuerySingle<T>(null, ...)`, `QueryStream<T>(null, ...)` and
`Execute(null, ...)`, on a database or a session, throw an `ArgumentNullException` naming `sql` and send no
command. 6.x passed a `null` text to the driver as the command text, and the driver failed or sent an empty command.
`Query`, `QuerySingle` and `Execute` fault the task they return; `QueryStream` throws when it is first enumerated
(see [Calls that still compile](#calls-that-still-compile)).

## 7. Bulk insert

`Table<T>().BulkInsert(items)` is the call, on the database or on a session. 7.0 changes what happens
inside it. The provider now receives a forward-only reader over the items instead of a `DataTable`, so memory stays
flat with the row count.

<!-- compiled: BulkInsertInASession -->
```csharp
await using var session = await database.OpenSession();
await session.Table<Reading>().BulkInsert(readings);
```

What an application can notice:

- **The timeout comes from the database or session that runs the insert**, `DatabaseOptions.BulkInsertTimeout`, and
  not from the connection or a static option. A `Use` session takes the timeout of its own database.
- **A lazy source is read during the write.** Key generators run during it, and after a failure only the items
  read have keys.
- **A source that uses cl2j.Database on the connection being written throws an `InvalidOperationException`**, and so
  do `Commit` and `Rollback` of a session on that connection. Read the data first, or use another connection.
  A source using raw ADO.NET on that connection is not covered: on SQL Server it throws, or the command hangs past
  its timeout; PostgreSQL and `MySqlBulkCopy` throw.
- **SQL Server outside any transaction:** the copy has a transaction of its own unless the connection is already in
  one (one more round trip, `SELECT @@TRANCOUNT`), so a cancelled or failed copy keeps nothing.
- **PostgreSQL:** a source failure or a cancellation aborts the caller's transaction, which must be rolled back.
- **MySQL:** rows read before a source failure stay visible in the caller's transaction until its rollback (with
  the batched strategy, the batches already sent). The bulk copy takes the source through an `IEnumerable<DataRow>`
  overload, because a failing reader left the connection `Broken`.
- **Cancellation reaches the write itself.** The connection stays open and, without a caller transaction, nothing
  is written.
- **An empty source on SQL Server no longer fails** on a missing table or a foreign transaction.
- **A `null` items collection is an `ArgumentNullException`.** A `null` element fails as before, with a
  `TargetException`.
- **PostgreSQL's "column is missing from the rows" exception is gone.**
- **A command builder instance given to one database is refused for a second one**, with an
  `InvalidOperationException`, across service collections too (many test hosts over one static builder, for
  example). With `Entity<T>` configured it surfaces as an `OptionsValidationException` with the same message.

An entity whose only column is an identity now stores one row per item, with `Insert` and with `BulkInsert`, on the
three providers. In 6.x most of these calls stored nothing or failed, depending on the provider.

### The builder's `BulkInsert` takes the options

`RelationalCommandBuilder.BulkInsert` and `ICommandBuilder.BulkInsert` take the `DatabaseOptions` as their third
parameter. A call from your own code passes them; `null` throws an `ArgumentNullException`. A direct call
generates no keys and takes its timeout from the options it is given.

<!-- 6.x, text only -->
```csharp
await builder.BulkInsert(connection, readings, cancellationToken);
```

<!-- compiled: DirectBulkInsert -->
```csharp
var options = new DatabaseOptions { BulkInsertTimeout = TimeSpan.FromMinutes(5) };
await builder.BulkInsert(connection, readings, options, cancellationToken);
```

A derived builder that re-implements `ICommandBuilder.BulkInsert` with the old signature **still compiles and is
silently not called any more**: the interface member it used to implement is now implemented by the base class.
Re-implement the new one:

<!-- 6.x, text only -->
```csharp
Task ICommandBuilder.BulkInsert<TIn>(DbConnection connection, IEnumerable<TIn> items, CancellationToken cancellationToken, DbTransaction? transaction)
```

<!-- compiled: DerivedBuilderBulkInsert -->
```csharp
public sealed class TracedSqlServerBuilder : SqlServerCommandBuilder, ICommandBuilder
{
    Task ICommandBuilder.BulkInsert<TIn>(DbConnection connection, IEnumerable<TIn> items, DatabaseOptions options, CancellationToken cancellationToken, DbTransaction? transaction)
    {
        // your own work here, then the builder's
        return BulkInsert(connection, items, options, cancellationToken, transaction);
    }
}
```

`DataTableHelpers.CreateDataTable` is removed: bulk insert is `Table<T>().BulkInsert`, and a provider reads the rows
from the reader it is given ([Writing or extending a provider](#10-writing-or-extending-a-provider)).

## 8. Testing and fakes

A class that implements `IDatabase` or `IDatabaseSession` itself, a decorator or a fake, has two things to do in 7.0. A fake
made with `DispatchProxy` has them only if its callers use them: see the second one.

**Add the token to the raw-SQL members.** `Execute`, `Query<T>` and `QuerySingle<T>` of `IDatabase` take a
`CancellationToken cancellationToken = default` as their last parameter: a class that implements `IDatabase` declares it
and forwards it (the sample below does).

**Implement `Table<T>()` and `Table<T>(name, schema)`.** In 6.x a fake answered the entity members of
`IDatabase` (`Insert<T>`, `Query<T>`, ...). Those are gone, and the table operations are on the view, so a fake answers
`Table<T>()` with a fake view. `IDatabaseTable<T>` is an interface: nothing about the real database is needed.
This is required of a class that implements `IDatabase`, which does not compile without the two members. A fake made
with `DispatchProxy`, as below, has no member to implement: it answers a `Table<T>()` call only if its callers make
one, and a fake whose callers never use a table operation (raw SQL only, or no database call at all) has nothing to add
for 7.0.

<!-- compiled: FakeOrderTable -->
```csharp
public class FakeOrderTable : DispatchProxy
{
    public List<Order> Inserted { get; } = [];

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        switch (targetMethod!.Name)
        {
            case nameof(IDatabaseTable<Order>.Insert):
                Inserted.Add((Order)args![0]!);
                return Task.FromResult<object?>(null);
            case nameof(IDatabaseTable<Order>.Query):
                return Task.FromResult(Inserted.ToList());
            default:
                throw new NotSupportedException(targetMethod.Name);
        }
    }
}
```

<!-- compiled: FakeDatabase -->
```csharp
public class FakeDatabase : DispatchProxy
{
    public IDatabaseTable<Order> Orders { get; set; } = null!;

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        => targetMethod!.Name == nameof(IDatabase.Table) && targetMethod.GetGenericArguments()[0] == typeof(Order)
            ? Orders
            : throw new NotSupportedException(targetMethod.Name);
}
```

<!-- compiled: FakeTable -->
```csharp
var orders = DispatchProxy.Create<IDatabaseTable<Order>, FakeOrderTable>();
var database = DispatchProxy.Create<IDatabase, FakeDatabase>();
((FakeDatabase)(object)database).Orders = orders;

await database.Table<Order>().Insert(new Order { Id = "ord_1" });
var rows = await database.Table<Order>().Query();   // the order inserted above
```

**A decorator forwards `Table<T>()` to the database it wraps.** 6.x decorators had nothing to forward: the entity calls
went through `CreateConnection`, which is gone.

<!-- compiled: Decorator -->
```csharp
public sealed class CountingDatabase(IDatabase inner) : IDatabase
{
    public int Calls { get; private set; }

    public Task<int> Execute(string sql, object? param = null, CancellationToken cancellationToken = default) { Calls++; return inner.Execute(sql, param, cancellationToken); }

    public Task<List<T>> Query<T>(string sql, object? param = null, CancellationToken cancellationToken = default) { Calls++; return inner.Query<T>(sql, param, cancellationToken); }

    public Task<T?> QuerySingle<T>(string sql, object? param = null, CancellationToken cancellationToken = default) { Calls++; return inner.QuerySingle<T>(sql, param, cancellationToken); }

    public IDatabaseTable<T> Table<T>() => inner.Table<T>();

    public IDatabaseTable<T> Table<T>(string name, string? schema = null) => inner.Table<T>(name, schema);
}
```

`OpenSession`, `BeginTransaction`, `Use` and `Sql` are default interface members that throw a `NotSupportedException`
naming the type, so a decorator that only wraps the raw-SQL members still compiles; forward those four too if your
code opens sessions through it.

## 9. Drivers

Each provider moves to the next major of its driver. The statements, the type map and the bulk load are unchanged;
these are the changes of the drivers an application can reach. The provider pages give the same lists, with how to
keep the old behaviour.

| Provider | Driver | Page |
|---|---|---|
| `cl2j.Database.SqlServer` | `Microsoft.Data.SqlClient` 6 to 8 | [Upgrading to 7.0](providers/sqlserver.md#upgrading-to-70) |
| `cl2j.Database.PostgreSql` | `Npgsql` 10 to 11 | [Migrating to 7.0: Npgsql 11](providers/postgresql.md#migrating-to-70-npgsql-11) |
| `cl2j.Database.MySql` | `MySqlConnector` 2.6 to 3.0 | [Upgrading to 7.0](providers/mysql.md#upgrading-to-70-mysqlconnector-30) |

**SQL Server (`Microsoft.Data.SqlClient` 8)**

- `MultiSubnetFailover` is on when the connection string does not set it. Over TCP the addresses a name resolves to
  are tried in parallel, a remote server named without a protocol prefix no longer falls back to Named Pipes, and a
  login attempt no longer gets the whole `Connect Timeout` (8 %, then 16 %, and so on), so a server that is always
  slow to answer can time out where it used to connect. `MultiSubnetFailover=False` restores it.
- The wait for a pooled connection counts against `Connect Timeout`.
- Microsoft Entra authentication needs the package `Microsoft.Data.SqlClient.Extensions.Azure`, in the version of
  `Microsoft.Data.SqlClient`. `Azure.Identity` and the `Microsoft.Identity.*` packages are no longer transitive
  dependencies. Always Encrypted with `Attestation Protocol=AAS` needs the same extension.
- `Type System Version=SQL Server 2000` and `SQL Server 2005` are refused, and SQL Server 2005 is unsupported.
- `float16` vector columns come back as vectors; `Vector Type Support=v1` keeps the old form.
- The provider references `Microsoft.Bcl.Cryptography` 10.0.16 directly, to lift a vulnerable transitive version.
  Leave it as it is.
- `Encrypt`, `TrustServerCertificate` and the authentication defaults are unchanged.

**PostgreSQL (`Npgsql` 11)**

- A connection string holding `Multiplexing` or `Write Coalescing Buffer Threshold Bytes` is refused with an
  `ArgumentException`, even with `Multiplexing=false`. Remove both keywords.
- The pool metric label (`db.client.connection.pool.name`) is the `Application Name` of the connection string when
  there is one, instead of the connection string.
- A reference to `Npgsql.DependencyInjection` kept next to the provider makes `AddNpgsqlDataSource` ambiguous
  (`CS0121`). Remove the package reference.
- `NpgsqlLargeObjectManager` and `NpgsqlLargeObjectStream` no longer exist; call `lo_get`, `lo_put` and `lo_open`
  in SQL.
- A `COPY` timeout of 0 is infinite, like -1.

**MySQL (`MySqlConnector` 3.0)**

- Under `GuidFormat=Binary16`, a `varbinary(16)` column is no longer read as a `Guid` by `GetValue`: your own
  code that expected one gets bytes (call `GetGuid`). `Guid` properties and keys of your entities read as before,
  optional ones and generated keys included. A 16-byte `byte[]` property on such a column can now be read.
- Traces follow the stable database conventions only: `db.system`, `db.statement`, `db.name` and the other old
  names are gone, `WithSemanticConventionsKinds` is obsolete, and `OTEL_SEMCONV_STABILITY_OPT_IN` is ignored.
- A `TransactionScope` with `IsolationLevel.Unspecified` runs `SERIALIZABLE`. Name the level.
- With `ConnectionReset=False`, a pooled connection whose database was changed keeps its session state.
- `GetSchema("Tables")` returns several columns as `ulong` instead of `long`.
- With `UseCompression=True` on .NET 11, `zstd` is preferred over `zlib`.
- A reader that the source generator wrote with an earlier package keeps its old cast for an optional `Guid` until the
  project that consumes the package is rebuilt: rebuild it.

`cl2j.Database.MySql.MySqlCommandBuilder` is public and shares its name with `MySqlConnector.MySqlCommandBuilder`: a
file that imports both needs an alias.

## 10. Writing or extending a provider

This section is for an application that derives a command builder, implements `ICommandBuilder` or
`IDatabase`, or writes a provider. [Implementing a provider](providers/implementing-a-provider.md) shows the whole.

| 6.x | 7.0 |
|---|---|
| `SqlServerCommandBuilder`, `MySqlCommandBuilder` and `PostgreSqlCommandBuilder` were internal and sealed | Public and not sealed: derive one, and register it with `AddSqlServerDatabase<TBuilder>(o => ..., sp => new TBuilder())` (and the MySQL and PostgreSQL equivalents, named or not). The factory must return a new instance for each database; `null` throws a `DatabaseException`. |
| `GetInsertStatement(Type)` and the ten other `Type`-based statement methods of `RelationalCommandBuilder` and `ICommandBuilder` | Gone from both. A builder that derives from `RelationalCommandBuilder` overrides the `TableDescriptor`-based members, `GetInsertStatement(TableDescriptor)` and so on. A class that implements `ICommandBuilder` itself implements those eleven members in place of the `Type` ones. A call with `typeof(T)` fails to compile; build the descriptor with `TableDescriptorFactory.Create(type, formatter)`. A `null` or `default` argument now binds to the descriptor member: see [Calls that still compile](#calls-that-still-compile). |
| `RelationalCommandBuilder(IIdentifierGenerator?)`, the provider builder constructors that took one, `ICommandBuilder.IdentifierGenerator` | A protected parameterless constructor, and the public parameterless constructor of each provider builder. |
| `GuidIdentifierGenerator`, and its static `Default` | Gone with `IIdentifierGenerator`. It made the prefix and `Guid.NewGuid().ToString("N")`: use `PrefixedStringKeyGenerator` (or `KeyPrefix` on the attribute) with `KeyOrdering.Random` for a string key of the same shape, or leave the ordering to its default for one made from a version 7 `Guid` (see [A generated string key with a prefix](#a-generated-string-key-with-a-prefix)), or `GuidV7KeyGenerator` for a `Guid` key. |
| `DatabaseConnectionContext` (`GetDatabaseOptions(connection)`, for provider packages) | Gone: a connection carries no context. A provider reads the timeout from `BulkWrite.TimeoutSeconds`, and an application hands a connection of its own to `db.Use(connection, transaction)`. |
| `WriteBulkAsync(DbConnection, TableDescriptor, IReadOnlyList<ColumnDescriptor>, DataTable, CancellationToken, DbTransaction?)` | `WriteBulkAsync(BulkWrite, CancellationToken)`. `BulkWrite.Rows` is a forward-only `DbDataReader` of stored values. |
| The ten public `CommandBuilderHelpers.Get...Statement(Type, ...)` statics (`GetInsertStatement(typeof(T), formatter)` and so on), and `CommandBuilderHelpers` itself | Gone: the class is internal. A statement is written by the builder: override `GetInsertStatement(TableDescriptor)` and the others to change one, or call the builder's own member with `TableDescriptorFactory.Create(type, formatter)` for the descriptor. |
| `DescriptorsHelpers`: `type.GetTableMetaData()`, `type.GetTableProperties()`, `propertyInfo.GetColumnName()` and `columns.GetKeys()` | Gone: the class is internal, and nothing generated or provider-side calls it. Describe the type once with `TableDescriptorFactory.Create(type, formatter)` and read `Name` and `Schema` (instead of `GetTableMetaData`), `Columns` (the readable, non-ignored properties, with their resolved names, instead of `GetTableProperties` and `GetColumnName`) and `Keys` (instead of `GetKeys`). |
| `CommandBuilderHelpers.IsSuppliedByTheServer(column)` | `column.KeySource == KeySource.Server` |
| `CommandBuilderHelpers.IsIdentity(column)` | `builder.HasIdentityReadBack(column)` |
| `DataTableHelpers.CreateDataTable` | Gone: read `BulkWrite.Rows`. |
| `BaseDatabase(options, logger)` and `SqlServerDatabase(connectionString, options, logger)` (and the MySQL and PostgreSQL ones) | `BaseDatabase(commandBuilder, options, logger)` and the four-argument constructors. |
| `public abstract Task<DbConnection> CreateConnection()` and `Attach(connection)` on `BaseDatabase` | `protected abstract Task<DbConnection> CreateConnection()`, which returns the connection: there is nothing to attach. |
| `ColumnDescriptor.ColumnAtribute` | `ColumnDescriptor.ColumnAttribute` |
| The settable properties of `TableDescriptor` (`Name`, `NameFormatted`, `Schema`, `Columns`, `Keys`) and of `ColumnDescriptor` (`Name`, `NameFormatted`, `Property`, `ColumnAttribute`, `IsPartOfCompositeKey`), and `Columns` and `Keys` as `List<ColumnDescriptor>` | The properties are `init`, and `Columns` and `Keys` are `IReadOnlyList<ColumnDescriptor>` that cannot be cast back to a `List`. A descriptor is cached and shared by every call on the database: a builder reads the one it receives and never writes to it. To describe something else, build a new `TableDescriptor` or `ColumnDescriptor` with an object initializer. |

A provider that changed a statement by overriding the `Type` method overrides the table method:

<!-- 6.x, text only -->
```csharp
public override TextStatement GetInsertStatement(Type type)
```

<!-- compiled: DerivedBuilderStatement -->
```csharp
public override TextStatement GetInsertStatement(TableDescriptor table)
{
    var statement = base.GetInsertStatement(table);
    statement.Text += " -- audited";
    return statement;
}
```

A provider for another engine writes the rows from the reader:

<!-- 6.x, text only -->
```csharp
protected override Task WriteBulkAsync(DbConnection connection, TableDescriptor table, IReadOnlyList<ColumnDescriptor> columns, DataTable data, CancellationToken cancellationToken, DbTransaction? transaction)
```

<!-- compiled: DerivedBuilderWriteBulk -->
```csharp
protected override async Task WriteBulkAsync(BulkWrite write, CancellationToken cancellationToken)
{
    var values = new object[write.Columns.Count];
    while (await write.Rows.ReadAsync(cancellationToken))
    {
        write.Rows.GetValues(values);   // the stored values, in the order of write.Columns
        await InsertRow(write, values, cancellationToken);
    }
}
```

`write.Rows` is valid only until `WriteBulkAsync` returns. A custom `WriteBulkAsync` can use ADO.NET only on
`write.Connection`: library operations on it are refused while it writes. The `GetFieldType` of an enum column is its
integer type. PostgreSQL's `COPY` value writing cannot be overridden piece by piece: a derivative that differs there
overrides `WriteBulkAsync` whole.

Other changes of the provider contract:

- A provider that adds `string` to `IsServerSuppliedType` and returns it from `GetIdentityRetrieval` also overrides
  `HasIdentityReadBack`.
- `IsServerSuppliedType` and `HasIdentityReadBack` are the new overridable key rules; the three providers' answers
  are `int`, `long` and `Guid`, read back for all of them but `Guid` and `string`.
- `ColumnAttribute` of a column configured in code is a copy that merges the code settings over the attribute, so a type
  mapper that reads `ColumnAttribute.Length` sees the length given in code. The settings of a column are resolved
  once, when the descriptor is built, and its `ColumnAttribute` can no longer be reassigned to change behaviour: a
  `ColumnDescriptor` made by hand, in a provider test for example, no longer drives it.
- The `ColumnAttribute` of a described column, and the one a hook such as `GetJsonColumnType` receives, is frozen: writing
  to one of its settings (`column.ColumnAttribute.Length = 10`) throws `InvalidOperationException`, where 6.x changed
  every later statement of the database. Read it and keep what you compute in your own state. The attribute on a
  property, read by reflection, is a new object each time and stays writable. Only the settings `ColumnAttribute`
  declares are frozen, not those a derived attribute class adds.
- `GetColumnKeyType` stays: it declares the key of a `CREATE TABLE`. An override of it is now taken as already `NOT NULL`
  for a key the server does not supply: the library adds no `NOT NULL` after its text, so one that wants it writes it.
- `BulkWrite.HasRows` reads the first item of the source, so it can throw the source's failure.
- On SQL Server, a bulk insert on a connection with a pending `SqlTransaction` the caller did not pass still fails,
  with another message than in 6.x.
- `ColumnDescriptor.ToString()` prints `Key=Key` or `Key=None`, where 6.x printed the name of the `KeyType`
  (`Key`, `None`, `AutoGeneratedKey` or `SelfGeneratedKey`).

A class that implements `IDatabase` directly keeps compiling when 7.0 adds default members for sessions, but must
implement `Table<T>()` ([Testing and fakes](#8-testing-and-fakes)).

## 11. Smaller changes

- **The log text of a raw query names the member.** The trace of `Query<T>` of a database read `GetAll<T>(param) -> n [ms]`,
  and its exceptions `Database.GetAll<T>` and, for `QuerySingle<T>`, `Database.Get<T>`. They now read `Query<T>(param) -> n [ms]`,
  `Database.Query<T>` and `Database.QuerySingle<T>`, as the entries of `Database.QueryStream<T>`, `Database.Execute` and
  `Database.Table<T>.Operation` already did, and the trace of a session reads the same. A log search or an alert that matches
  the old text moves to the new.
- **A container without an `ILoggerFactory`** now makes the creation of the database throw. In 6.x the database
  logged to nothing, or to a bare `ILogger`. Every `Add...Database` call registers the logging services, so this
  only happens when the application removes the factory.
- **An invalid model fails at host start.** A class configured with `Entity<T>` that cannot be described stops the
  host with an `OptionsValidationException` naming the type and the property, and resolving the command builder
  directly throws the `DatabaseException`. An invalid attribute-only declaration still fails on the first query.
- **Descriptors and row readers are cached with the command builder of their database**, not for the process: nothing
  keeps a builder alive after the database that owns it is gone.
- **Reading a `Guid` handed back as bytes** (an optional `Guid` or a `Guid?` on a `varbinary(16)` column under
  MySqlConnector 3) goes through `GetGuid`; a reader generated before this release keeps its cast until the
  project is rebuilt.
- **Two databases that map one type differently** each read it through their own mapping.
- **Table mapping and foreign keys:** a table given in code or by `MapTable` digests an attribute `[ForeignKey]`
  name, so one type mapped to two tables on one server does not emit the same constraint twice.
- **The JSON write options are fixed.** 6.x: `ConnectionExtensions.JsonSerializeOptions` was a public static field, and
  `ConnectionExtensions.ToJsonString<T>` a public method, so a program could change how every `Json` column is written
  for the whole process. 7.0: both are internal, and `ConnectionExtensions` has no public member left. The write options
  are those of [JSON columns](json-columns.md#write-options): they cannot be changed. A property that needs another
  shape is handled on the type itself: `System.Text.Json` attributes on its properties (for example `[JsonPropertyName]`
  or `[JsonConverter]`) apply when the column is written and when it is read.
- **`cl2j.Database.Helpers.Types`** (the `Type` constants `TypeInt`, `TypeString` and so on) is internal. A provider
  writes `typeof(int)`, `typeof(string)` and the like.

## Calls that still compile

Every removed call fails to compile, with these exceptions. Search for them.

| Call | What it does in 7.0 |
|---|---|
| `db.QueryStream<T>(default)` | Binds to `QueryStream<T>(string sql, object? param, CancellationToken)` with a `null` text, and throws an `ArgumentNullException` naming `sql` on the first enumeration. With nullable annotations it warns (`CS8625`). It bound to the token overload in 6.x. |
| `builder.BulkInsert(connection, items, default, default)` | Binds `options = null` and throws an `ArgumentNullException` at run time. |
| A derived builder's `BulkInsert` with the old signature | Compiles, and is never called: see [Bulk insert](#the-builders-bulkinsert-takes-the-options). |
| `connection.Query<T>(...)` and its siblings, with another package's `DbConnection` extensions of the same names in scope | Bind to that package. |
| `builder.GetInsertStatement(null)`, `GetQueryStatement(null, null)`, and the same with `default`, on an `ICommandBuilder` or a `RelationalCommandBuilder` | Compile, and bind to the `TableDescriptor` member. The `Type` member they bound to in 6.x is gone, and a `null` descriptor throws an `ArgumentNullException` naming `table`: there is no table to describe. |
| `db.Query<T>(null)`, `QuerySingle<T>(null)`, `Execute(null)` | Bind to the raw-SQL overload, as in 6.x, and now throw an `ArgumentNullException` naming `sql` instead of passing `null` to the driver. |

## New in 7.0, nothing to migrate

Sessions and `Use`, `Sql($"...")` and `AnsiString`, code configuration with `Entity<T>`, conventions with
`Conventions(...)`, key generators, derivable providers and the streaming bulk insert are additions. The pages
[Sessions](sessions.md), [Queries](queries.md), [Model configuration](model-configuration.md), [Keys](keys.md) and
[Bulk insert](bulk-insert.md) describe them.
