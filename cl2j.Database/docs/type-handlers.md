# Type handlers

Since 6.7.0, an entity can have properties of your own types, such as `Email`, `Money` or `OrderId`,
with no primitive property behind them. A **type handler** converts the type to and from a *stored
type* the library already maps; the DDL, the parameters, the bulk insert and the reads then work from
that stored type. It behaves the same on SQL Server, MySQL and PostgreSQL.

Handlers belong to one database, registered in the container.

## Declaring a handler

```cs
using cl2j.Database.TypeHandlers;

public sealed record Email(string Address);
public readonly record struct Money(decimal Amount);
public readonly record struct OrderId(int Value);

public sealed class EmailHandler : TypeHandler<Email, string>
{
    public override string ToStored(Email value) => value.Address;

    public override Email FromStored(string value) => new(value);
}
```

Register it on the builder the provider registration returns, as a class or as two functions:

```cs
using cl2j.Database;
using cl2j.Database.SqlServer;

services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
    .AddTypeHandler(new EmailHandler())
    .AddTypeHandler<Money, decimal>(m => m.Amount, d => new Money(d))
    .AddTypeHandler<OrderId, int>(id => id.Value, v => new OrderId(v));
```

`AddMySqlDatabase` and `AddPostgreSqlDatabase` return the same builder.

The handlers apply to the `IDatabase` resolved from the container and to the connections its
`CreateConnection()` opens. A connection you create yourself (`new SqlConnection(...)`) and the legacy
`Register()` path have none.

## Using the types

```cs
using cl2j.Database.DataAnnotations;

[Table("Orders")]
public class Order
{
    public OrderId Id { get; set; }                       // int IDENTITY PRIMARY KEY

    [Column(Length = 100, Required = true)]
    public Email Contact { get; set; } = null!;           // varchar(100) NOT NULL

    [Column(Length = 100)]
    public Email? Backup { get; set; }                    // varchar(100) NULL

    [Column(Length = 18, Decimals = 2)]
    public Money Total { get; set; }                      // decimal(18,2)

    public OrderId? Parent { get; set; }                  // int NULL
}
```

```cs
await using var connection = await database.CreateConnection();
await connection.CreateTable<Order>();

var order = new Order { Contact = new Email("ada@example.com"), Total = new Money(42m) };
await connection.Insert(order);                                     // order.Id is the server's number
OrderId id = await connection.Insert<Order, OrderId>(new Order { Contact = new Email("bob@example.com") });

var same = await connection.QueryKey<Order>(order.Id);              // the domain value, or the int
var byContact = await connection.Query<Order>(new { Contact = new Email("ada@example.com") });
var cheap = await connection.Query<Order>("SELECT * FROM [Orders] WHERE [Total] < @max", new { max = new Money(100m) });

order.Total = new Money(50m);
await connection.Update(order);
await connection.UpdateColumn(order, nameof(Order.Backup), new Email("ada@example.org"));

await connection.BulkInsert([new Order { Contact = new Email("cyd@example.com") }]);

await foreach (var row in connection.QueryStream<Order>())
    Console.WriteLine(row.Contact.Address);

await connection.DeleteKey<Order>(id);
```

The column takes its type from the stored type, and `[Column]` applies to it: a `string` stored type
uses `Length`, a `decimal` one requires `Length` and uses `Decimals`. Parameters are declared the same
way as for a property of the stored type (see
[Parameters and the plan cache](parameters-and-plan-cache.md)).

## Which types

- **The property type `T`**: any type the library does not map already, including an enum or an unsigned
  integer. A `Nullable<T>` property uses the handler of `T`; do not register one for `T?`.
- **The stored type**: `bool`, `byte`, `short`, `int`, `long`, `float`, `double`, `decimal`, `Guid`,
  `string`, `char`, `byte[]`, `DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly`, `TimeSpan`, or an enum.

`AddTypeHandler` throws an `ArgumentException` for a type outside these rules, and an
`InvalidOperationException` for a second handler of the same type on the same database.

A type with no handler is treated as before: `CreateTable` throws a `DatabaseException` unless the
column declares a `TypeName`, and a read casts what the provider returns (a `string[]` on PostgreSQL,
for example).

## Null

`null` and SQL `NULL` never reach a handler: a null property is written as `NULL`, and a `NULL` column
reads as null (the default value of a non-nullable struct, for an optional column). A `NULL` in a key or
`Required` column is the same provider exception the stored type gives. `ToStored` may return null,
which writes `NULL`.

## Keys

A handled key follows its stored type ([Keys](keys.md)):

| Stored type | `KeyType.Key`, alone | |
|---|---|---|
| `int`, `long` | identity | `Insert` writes the number back through the handler; `Insert<Order, OrderId>` returns one. |
| `Guid` | server default | Not read back. Declare `SelfGeneratedKey` to set the id yourself. |
| `string` | sent as set | Needs a `Length`. |

`AutoGeneratedKey` needs a **string-stored** type: the [identifier generator](keys.md#identifier-generators)
returns a string, which goes through `FromStored`. `NewKey<T>()` returns that string too, not the
domain type. `QueryKey`, `QueryKeys` and `DeleteKey` take the domain value or the stored one.

## An enum stored as text

```cs
public enum Priority { Low, Normal, High }

services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
    .AddTypeHandler<Priority, string>(p => p.ToString(), s => Enum.Parse<Priority>(s));

[Table("Ticket")]
public class Ticket
{
    [Column(Length = 36, Key = KeyType.AutoGeneratedKey)]
    public string Id { get; set; } = null!;

    [Column(Length = 10)]
    public Priority Priority { get; set; }                // varchar(10), nullable unless Required
}
```

A handled enum column follows the stored type: it is not forced `NOT NULL` as a plain enum column is.

## Several databases

Each registration has its own handlers, so one type can be stored differently in two databases:

```cs
services.AddSqlServerDatabase("orders", o => o.ConnectionString = ordersConnectionString)
    .AddTypeHandler(new EmailHandler());
services.AddPostgreSqlDatabase("archive", o => o.ConnectionString = archiveConnectionString)
    .AddTypeHandler<Email, string>(e => e.Address.ToLowerInvariant(), s => new Email(s));
```

## Limits

- **Dependency injection only.** There is no static registration.
- **The type match is exact.** A handler of a base class or an interface does not serve a derived type,
  and there are no open generic handlers.
- **Per type, not per property.** `[Column(Json = true)]` wins: a JSON property uses no handler.
- **`AutoGeneratedKey` needs a string-stored type.**
- **An entity with a handled enum column uses the [run-time reader](row-reader.md)**, not the generated one.
- **Conversions are synchronous**, and one handler instance serves every connection, so it must be
  thread-safe. What it throws reaches the caller as it is.
- **Command builders** of your own must derive from `RelationalCommandBuilder`, or resolving the database
  throws a `DatabaseException`.
- Provider-specific column types (geography, arrays) are not stored types.
