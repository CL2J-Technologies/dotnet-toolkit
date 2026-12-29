# Extending cl2j.Database

| I want to ... | Use | Cost |
|---|---|---|
| [store a type of my own](#a-type-of-my-own) (`Email`, `OrderId`) | a [type handler](type-handlers.md) | One handler. The entity keeps its generated reader. |
| [replace how a built-in type is stored](#replace-how-a-built-in-type-is-stored) | a type handler for the built-in type | Applies to every property of that type on the database. Those entities move to the run-time reader. |
| [use a provider-specific column type](#a-provider-specific-column-type) (`jsonb`, an array, a spatial type) | a type handler with `GetColumnType`, and `PrepareParameter` or `Read` when needed | The handler is tied to one provider. |
| [store an enum as text](#an-enum-as-text) | a type handler for the enum | Entities with that enum move to the run-time reader. |
| [set the column type of one property](#a-column-type-for-one-property) | `[Column(TypeName = "...")]` | None. It changes the declaration, not the conversion. |
| [apply a rule that depends on the column](#extend-the-type-mapping) (its name, its length, its entity) | a type mapper that extends the provider's | One class. Only the columns it gives a handler to are converted. |
| [decide the whole type table myself](#replace-the-type-mapping) | a type mapper that replaces the provider's | You answer for every column. |
| [produce my own keys](#my-own-key-generator) | a key generator named on the column | One class. |
| [read and write another table](#another-table) (an archive, a table per tenant) | `Table<T>(name)`, or `MapTable<T>` for a whole database | Nothing to the entity. A view of a named table builds its statements once, so keep it. |
| [support a related engine](#a-related-engine) (one that speaks nearly the SQL of SQL Server, MySQL or PostgreSQL) | a provider derived from one of the three | What differs, and tests against the engine. |
| [change which keys the server supplies](#key-rules) | two members of the command builder of a derived or own provider | A class. It applies to every entity of the database. |
| [support another database engine](#another-database-engine) | a provider, on `RelationalCommandBuilder` | The largest: SQL dialect, type map, bulk insert, tests. |

A rule about every class rather than one type (table and column naming, the key, the default string
length) is a [convention](model-configuration.md#conventions).

Except for [a table view](#another-table), which you make where you need it, everything here belongs
to one database: you set it up when you register that database in the container, so two databases of
one application can be extended differently.

**What it costs.** An entity that uses no extension has no per-row work added beyond a null check
where a value is bound: it keeps its statements, its parameters and its reader. A handled column
converts each value it writes and reads.
An entity with a handler of a **new** type keeps the reader [generated at build time](row-reader.md).
An entity with a handler of a **built-in type or an enum** is read by the run-time reader instead,
which is built on the first read of the type, so that first read is slower. The same holds whether
the handler comes from `AddTypeHandler` or from a [type mapper](#extend-the-type-mapping). The later
reads of the run-time reader were [measured](../../benchmarks/README.md#generated-reader-against-run-time-reader-steady-state)
on an entity without a handler: the same speed as the generated reader from 100 rows up, at most about
25 ns per call more at one row, the same allocations. What the conversion of a handled value costs was not measured.

Each example below is compiled and run by a documentation test of the repository (the PostgreSQL ones against
PostgreSQL, the others against SQL Server). The `using` lines are left out. The statements use `services` (an
`IServiceCollection`) and `connectionString`; the types they need come first.

## A type of my own

**When.** A property has a type the library does not map, such as `Email`, `Money` or `OrderId`, and
you do not want a primitive property behind it.

<!-- compiled: Extending1 -->
```cs
public sealed record Email(string Address);

public readonly record struct OrderId(int Value);

public sealed class EmailHandler : TypeHandler<Email, string>
{
    public override string ToStored(Email value) => value.Address;

    public override Email FromStored(string value) => new(value);
}

[Table("Orders")]
public class Order
{
    public OrderId Id { get; set; }                       // int IDENTITY PRIMARY KEY

    [Column(Length = 100, Required = true)]
    public Email Contact { get; set; } = null!;           // varchar(100) NOT NULL

    [Column(Length = 100)]
    public Email? Backup { get; set; }                    // varchar(100) NULL
}
```

<!-- compiled: Extending2 -->
```cs
services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
    .AddTypeHandler(new EmailHandler())                                         // a class
    .AddTypeHandler<OrderId, int>(id => id.Value, value => new OrderId(value)); // or two functions

await using var provider = services.BuildServiceProvider();
var orders = provider.GetRequiredService<IDatabase>().Table<Order>();

await orders.DropTableIfExists();
await orders.CreateTable();

var order = new Order { Contact = new Email("ada@example.com") };
await orders.Insert(order);                                  // order.Id is the server's number
await orders.BulkInsert([new Order { Contact = new Email("bob@example.com"), Backup = new Email("b@example.com") }]);

var found = (await orders.Query(new { Contact = new Email("ada@example.com") })).Single();
Console.WriteLine($"{found.Id == order.Id} {found.Contact.Address} {found.Backup is null}");   // True ada@example.com True
```

**Behaviour.**

- **DDL.** The column is that of the stored type: `Length`, `Decimals`, `Required`, `Default` and
  `TypeName` apply as they would to a property of that type. A key follows the stored type too
  ([Keys](type-handlers.md#keys)).
- **Insert and update.** The value is converted when it is bound.
- **Bulk insert.** The values are converted as the rows are read, during the write.
- **Parameters.** A property of the type in an anonymous object is converted as well, and declared as
  the stored type.
- **Reads.** The stored value is read and passed to `FromStored`.
- **Null.** `null` and SQL `NULL` never reach the handler. `ToStored` may return null, which writes
  `NULL`.

**Cost and limits.** One conversion per value. The match is on the exact type (no base class,
interface or open generic), one handler per type and database, and the conversions are synchronous
and called from several threads. See [Type handlers](type-handlers.md).

## Replace how a built-in type is stored

**When.** Every property of a mapped type on a database needs another rule: here, every `DateTime` is
written in UTC and read back as UTC.

<!-- compiled: Extending3 -->
```cs
public sealed class UtcDateTimeHandler : TypeHandler<DateTime, DateTime>
{
    // A value of Unspecified kind is taken as local time.
    public override DateTime ToStored(DateTime value) => value.ToUniversalTime();

    public override DateTime FromStored(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
}

[Table("Visits")]
public class Visit
{
    public int Id { get; set; }

    public DateTime At { get; set; }

    public DateTime? Left { get; set; }
}
```

<!-- compiled: Extending4 -->
```cs
services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
    .AddTypeHandler(new UtcDateTimeHandler());

await using var provider = services.BuildServiceProvider();
var database = provider.GetRequiredService<IDatabase>();
var visits = database.Table<Visit>();

await visits.DropTableIfExists();
await visits.CreateTable();

var now = DateTime.Now;                                        // local time
await visits.Insert(new Visit { At = now });
await visits.BulkInsert([new Visit { At = now, Left = now }]);

foreach (var visit in await visits.Query())
    Console.WriteLine($"{visit.At.Kind} {(visit.At - now.ToUniversalTime()).Duration() < TimeSpan.FromSeconds(1)}");   // Utc True

// A DateTime in a parameter object goes through the handler too.
var recent = await database.Query<Visit>("SELECT * FROM [Visits] WHERE [At] > @since", new { since = now.AddMinutes(-1) });
Console.WriteLine(recent.Count);                               // 2
```

The stored type may differ from the property type: `AddTypeHandler<bool, string>(b => b ? "Y" : "N",
s => s == "Y")` stores every `bool` as text, and the columns are then declared, bound and read as
strings (give them a `Length`).

**Behaviour.**

- **DDL.** The column of the stored type; unchanged here.
- **Insert, update and bulk insert.** Every value of the type is converted.
- **Parameters.** Every parameter of the type on that database, **anonymous parameter objects
  included**. When the stored type is the property type, a key passed to `QueryKey` is also treated as
  a value of the property and converted.
- **Reads.** Through `FromStored`.
- **Null.** Never reaches the handler. A `NULL` in an optional column of a non-nullable struct reads as
  its default value, so a `DateTime` read this way keeps the `Unspecified` kind.

**Cost and limits.** Entities with a property of the type use the run-time reader (slower first
read). A registered handler has no per-property opt-out, except `[Column(Json = true)]`, which uses
no handler; to choose property by property, [extend the type mapping](#extend-the-type-mapping).

## A provider-specific column type

**When.** The column type exists on one engine only. The handler names it with `GetColumnType`. Two
more members are there when the defaults do not do:

- `PrepareParameter(parameter, column)` adjusts the parameter, after the provider has. PostgreSQL
  needs it for `jsonb`, because the server does not take text there.
- `Read(reader, ordinal)` replaces the read, to ask the provider's reader for what you want.

A property that only has to be serialized needs none of this: `[Column(Json = true)]` already declares
`jsonb` on PostgreSQL ([JSON columns](json-columns.md)). Use a handler when the conversion is yours.

<!-- compiled: Extending5 -->
```cs
public sealed record Payload(string Json);

public sealed record Tags(params string[] Values)
{
    public override string ToString() => string.Join(',', Values);
}

public readonly record struct Location(double X, double Y);

// jsonb: a column type and a parameter type.
public sealed class PayloadHandler : TypeHandler<Payload, string>
{
    public override string ToStored(Payload value) => value.Json;

    public override Payload FromStored(string value) => new(value);

    public override string? GetColumnType(ColumnDescriptor column) => "jsonb";

    public override void PrepareParameter(DbParameter parameter, ColumnDescriptor column)
        => ((NpgsqlParameter)parameter).NpgsqlDbType = NpgsqlDbType.Jsonb;
}

// An array: Npgsql types a string[] by itself, so the column type is enough.
public sealed class TagsHandler : TypeHandler<Tags, string[]>
{
    public override string[] ToStored(Tags value) => value.Values;

    public override Tags FromStored(string[] value) => new(value);

    public override string? GetColumnType(ColumnDescriptor column) => "text[]";
}

// A spatial type, stored as a type only the driver knows.
public sealed class LocationHandler : TypeHandler<Location, NpgsqlPoint>
{
    public override NpgsqlPoint ToStored(Location value) => new(value.X, value.Y);

    public override Location FromStored(NpgsqlPoint value) => new(value.X, value.Y);

    public override string? GetColumnType(ColumnDescriptor column) => "point";

    public override Location Read(DbDataReader reader, int ordinal) => FromStored(reader.GetFieldValue<NpgsqlPoint>(ordinal));
}

[Table("Places")]
public class Place
{
    public int Id { get; set; }

    public Payload Data { get; set; } = null!;

    public Tags Tags { get; set; } = null!;

    public Location At { get; set; }
}
```

<!-- compiled: Extending6 -->
```cs
services.AddPostgreSqlDatabase(o => o.ConnectionString = connectionString)
    .AddTypeHandler(new PayloadHandler())
    .AddTypeHandler(new TagsHandler())
    .AddTypeHandler(new LocationHandler());

await using var provider = services.BuildServiceProvider();
var places = provider.GetRequiredService<IDatabase>().Table<Place>();

await places.DropTableIfExists();
await places.CreateTable();

await places.Insert(new Place { Data = new Payload("{\"stars\": 5}"), Tags = new Tags("food", "open"), At = new Location(45.5, -73.6) });
await places.BulkInsert([new Place { Data = new Payload("{}"), Tags = new Tags("closed"), At = new Location(1, 2) }]);

var found = (await places.Query(new { Tags = new Tags("food", "open") })).Single();
Console.WriteLine($"{found.Data.Json} {found.Tags} {found.At.X}");        // {"stars": 5} food,open 45.5
Console.WriteLine((await places.Query()).Count);                          // 2
```

**Behaviour.**

- **DDL.** What `GetColumnType` returns, with the `DEFAULT` of the property appended. A `TypeName` on
  the property wins. `null` leaves the provider's type of the stored type; if the provider has none,
  only `CREATE TABLE` fails (`No column type for ...`), and a table made by other means can still be
  used.
- **Insert, update and parameters.** The value is converted, the provider prepares the parameter, then
  `PrepareParameter` runs, for a null value too.
- **Bulk insert.** `PrepareParameter` is **not** called: no bulk path binds parameters. On PostgreSQL,
  binary `COPY` writes a handled column that has a declared type (from `GetColumnType` or `TypeName`)
  under that type name, without its length or precision.
- **Reads.** `Read` when overridden, else the stored type is read as a property of that type would be,
  and passed to `FromStored`.
- **Null.** Never reaches `ToStored` or `FromStored`, and a `NULL` in an optional column never reaches
  `Read`.

**Cost and limits.** The handler only works on its provider; register it on that database. `Read` is
not used for the identity an insert returns. What the server can compare is the server's business:
a query by example needs an equality operator, which `point` does not have. The registration opens its
connections from the connection string alone, so a type that needs the driver configured in code is
not covered by this example.

## An enum as text

**When.** The column should hold the name of the value, not its number.

<!-- compiled: Extending7 -->
```cs
public enum Priority
{
    Low,
    Normal,
    High
}

[Table("Tickets")]
public class Ticket
{
    public int Id { get; set; }

    [Column(Length = 10)]
    public Priority Priority { get; set; }               // varchar(10), nullable unless Required

    [Column(Length = 10)]
    public Priority? Previous { get; set; }
}
```

<!-- compiled: Extending8 -->
```cs
services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
    .AddTypeHandler<Priority, string>(p => p.ToString(), s => Enum.Parse<Priority>(s));

await using var provider = services.BuildServiceProvider();
var database = provider.GetRequiredService<IDatabase>();
var tickets = database.Table<Ticket>();

await tickets.DropTableIfExists();
await tickets.CreateTable();

await tickets.Insert(new Ticket { Priority = Priority.High });
await tickets.BulkInsert([new Ticket { Priority = Priority.Low, Previous = Priority.Normal }]);

var high = (await tickets.Query(new { Priority = Priority.High })).Single();
Console.WriteLine($"{high.Priority} {high.Previous is null}");                                     // High True
Console.WriteLine((await database.Query<Ticket>("SELECT * FROM [Tickets] WHERE [Priority] = 'Low'")).Count);   // 1
```

**Behaviour.**

- **DDL.** A string column. It is not forced `NOT NULL` as a plain enum column is.
- **Insert, update, bulk insert and parameters.** The text is written.
- **Reads.** Parsed by `FromStored`; a text that names no value throws what `Enum.Parse` throws.
- **Null.** As for any handler: a nullable property writes and reads `NULL`.

**Cost and limits.** The handler applies to the enum on every entity of the database, and those
entities use the run-time reader (slower first read). Renaming a member changes what is stored.

## A column type for one property

**When.** One column needs another SQL type than the mapping gives, and the value converts by itself:
Unicode text, `money`, a longer date.

<!-- compiled: Extending9 -->
```cs
[Table("Products")]
public class Product
{
    public int Id { get; set; }

    [Column(TypeName = "nvarchar(100)", Required = true)]
    public string Name { get; set; } = null!;

    [Column(TypeName = "money")]
    public decimal Price { get; set; }
}
```

<!-- compiled: Extending10 -->
```cs
services.AddSqlServerDatabase(o => o.ConnectionString = connectionString);

await using var provider = services.BuildServiceProvider();
var products = provider.GetRequiredService<IDatabase>().Table<Product>();

await products.DropTableIfExists();
await products.CreateTable();

await products.Insert(new Product { Name = "Crème 焼き", Price = 4.5m });
await products.BulkInsert([new Product { Name = "Thé", Price = 3m }]);

var found = (await products.Query(new { Name = "Crème 焼き" })).Single();
Console.WriteLine($"{found.Name == "Crème 焼き"} {found.Price == 4.5m}");     // True True
```

**Behaviour.**

- **DDL.** The text is used as written.
- **Insert, update and parameters.** The value is not converted. A string or date parameter is
  declared to match the column ([Parameters and the plan cache](parameters-and-plan-cache.md)).
- **Bulk insert.** The driver converts. On PostgreSQL, binary `COPY` picks the wire type from the value
  for a property with a `TypeName` and no handler, and the server refuses a mismatch.
- **Reads.** The column has to come back as something the property type is read from
  ([Reading tables the library did not create](type-mapping.md#reading-tables-the-library-did-not-create)).
- **Null.** Unchanged.

**Cost and limits.** None at run time. It does not make a type the library cannot map readable or
writable by itself: when the value needs converting, use a handler. On a handled property, `TypeName`
wins over the handler's `GetColumnType`.

## Extend the type mapping

**When.** The rule depends on the column, not only on its type: a name, a length, the entity it
belongs to. A handler is a rule about a type, and is the simpler tool when that is all you need. Reach
for a type mapper when you want to choose by property, to change SQL types without converting
anything, to [replace the whole type table](#replace-the-type-mapping), or when you write a
[provider](providers/implementing-a-provider.md).

A `TypeMapper` answers two questions about a column: which handler converts it (`GetHandler`, `null`
for none) and what type `CREATE TABLE` declares (`GetColumnType`). `UseTypeMapper` hands you the
mapper of the provider, handlers of `AddTypeHandler` included, and takes the one to use. Derive from
`DelegatingTypeMapper` and call the base method before or after your own rule, which decides who wins.

<!-- compiled: Extending11 -->
```cs
public sealed class YesNoHandler : TypeHandler<bool, string>
{
    public override string ToStored(bool value) => value ? "Y" : "N";

    public override bool FromStored(string value) => value == "Y";

    public override string? GetColumnType(ColumnDescriptor column) => "char(1)";
}

public sealed class HouseRules(TypeMapper inner) : DelegatingTypeMapper(inner)
{
    private readonly YesNoHandler yesNo = new();

    // Theirs first: a handler registered for bool wins, ours only fills in, for a name starting with "Is".
    public override TypeHandler? GetHandler(ColumnDescriptor column)
        => base.GetHandler(column)
            ?? (column.Property.PropertyType == typeof(bool) && column.Property.Name.StartsWith("Is", StringComparison.Ordinal) ? yesNo : null);

    // Ours first: every string is Unicode. No conversion is involved.
    public override string? GetColumnType(ColumnDescriptor column)
    {
        if (column.Property.PropertyType != typeof(string))
            return base.GetColumnType(column);

        var length = column.Length;
        return length > 0 ? $"nvarchar({length})" : "nvarchar(max)";
    }
}

[Table("Members")]
public class Member
{
    public int Id { get; set; }

    [Column(Length = 100, Required = true)]
    public string Name { get; set; } = null!;      // nvarchar(100)

    public bool IsActive { get; set; }             // char(1), Y or N

    public bool Newsletter { get; set; }           // bit
}
```

<!-- compiled: Extending12 -->
```cs
services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
    .UseTypeMapper(ours => new HouseRules(ours));

await using var provider = services.BuildServiceProvider();
var database = provider.GetRequiredService<IDatabase>();
var members = database.Table<Member>();

await members.DropTableIfExists();
await members.CreateTable();

await members.Insert(new Member { Name = "Zoë 焼き", IsActive = true });
await members.BulkInsert([new Member { Name = "Bob", Newsletter = true }]);

var active = (await members.Query(new { IsActive = true })).Single();
Console.WriteLine($"{active.Name == "Zoë 焼き"} {active.IsActive} {active.Newsletter}");   // True True False
Console.WriteLine((await database.Query<Member>("SELECT * FROM [Members] WHERE [IsActive] = 'Y'")).Count);   // 1
```

**Behaviour.**

- **Composition.** Several `UseTypeMapper` calls on a database apply in the order registered, each
  given what the one before returned. The first is given the mapper of the provider.
- **DDL.** `TypeName` on a property wins, and `GetColumnType` is then not asked. A `null` from
  `GetColumnType` fails `CREATE TABLE`. The base method answers with the column type of the handler
  you gave, as `char(1)` above.
- **Declared type.** A column type your mapper names counts as declared, as a `TypeName` does: string
  and date parameters are declared to match the column, and PostgreSQL's `COPY` writes under it.
- **Writes, parameters and reads.** A column with a handler behaves as one with a registered handler.
  A column without one is not converted.
- **Parameter objects.** The mapper is also asked about the properties of an object passed as the
  parameters of your own SQL, so a rule on names applies to `new { IsActive = true }` too.
- **Json.** A `[Column(Json = true)]` column asks no mapper.

**Cost and limits.**

- Without `UseTypeMapper`, nothing is added, unless the provider has a mapper of its own.
- `GetHandler` is asked once per column when the entity is first described. `GetColumnType` is asked
  at most once per column, when first needed: `CREATE TABLE`, a string or `DateTime` parameter, a
  string key without a `Length`, or a PostgreSQL bulk insert. Neither is asked per row or per
  parameter.
- A column without a handler keeps the generated reader; its statements and parameters change only
  when a type is named for it. A handler on a built-in type or an enum moves the entity to the
  run-time reader.
- A named type changes the declaration, not the read: the column must come back as something the
  property type is read from, otherwise give it a handler.
- An exception thrown by `GetColumnType` surfaces only at `CREATE TABLE`. Elsewhere the column counts
  as having no declared type.
- A handler's `ClrType` must be the type of the property (the wrapped one for a `Nullable<T>`), and
  its stored type must not be a `Nullable<T>`.
- One instance serves every connection of its database: make it safe to call from several threads.
- It is registered through the container only, and the command builder of the database must derive
  from `RelationalCommandBuilder`, as those of the three providers do.

## Replace the type mapping

**When.** You do not want the provider's type table at all: a house standard says what every type is,
and a type outside it should be refused rather than guessed.

Derive from `TypeMapper` itself and ignore the argument of `UseTypeMapper`.

<!-- compiled: Extending13 -->
```cs
public sealed class HouseYesNoHandler : TypeHandler<bool, string>
{
    public override string ToStored(bool value) => value ? "Y" : "N";

    public override bool FromStored(string value) => value == "Y";
}

public sealed class HouseTypes : TypeMapper
{
    private readonly HouseYesNoHandler yesNo = new();

    public override TypeHandler? GetHandler(ColumnDescriptor column) => TypeOf(column) == typeof(bool) ? yesNo : null;

    public override string? GetColumnType(ColumnDescriptor column)
    {
        var type = TypeOf(column);
        var length = column.Length;

        if (type == typeof(int)) return "int";
        if (type == typeof(bool)) return "char(1)";
        if (type == typeof(decimal)) return "decimal(19,4)";
        if (type == typeof(string)) return length > 0 ? $"nvarchar({length})" : "nvarchar(max)";

        return null;   // CREATE TABLE refuses the column
    }

    private static Type TypeOf(ColumnDescriptor column)
        => Nullable.GetUnderlyingType(column.Property.PropertyType) ?? column.Property.PropertyType;
}

[Table("Bills")]
public class Bill
{
    public int Id { get; set; }

    [Column(Length = 100, Required = true)]
    public string Customer { get; set; } = null!;

    public decimal Total { get; set; }

    public bool Paid { get; set; }
}

[Table("Measures")]
public class Measure
{
    public int Id { get; set; }

    public double Value { get; set; }
}
```

<!-- compiled: Extending14 -->
```cs
services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
    .UseTypeMapper(_ => new HouseTypes());

await using var provider = services.BuildServiceProvider();
var database = provider.GetRequiredService<IDatabase>();
var bills = database.Table<Bill>();

await bills.DropTableIfExists();
await bills.CreateTable();

await bills.Insert(new Bill { Customer = "Ada", Total = 12.5m, Paid = true });
await bills.BulkInsert([new Bill { Customer = "Bob", Total = 3m }]);

var paid = (await bills.Query(new { Paid = true })).Single();
Console.WriteLine($"{paid.Customer} {paid.Total == 12.5m} {paid.Paid}");   // Ada True True

try
{
    await database.Table<Measure>().CreateTable();
}
catch (DatabaseException)
{
    Console.WriteLine("refused");                                          // refused: double is not in the table
}
```

**Behaviour.** As for [an extension](#extend-the-type-mapping), with nothing behind your answers:
handlers registered with `AddTypeHandler`, and any handler the provider's mapper gives, no longer
apply unless you ask the mapper you were given.

**Cost and limits.** You answer for every column of every entity of the database. The rest of the SQL
dialect stays the provider's: identity and key declarations, `DEFAULT`, JSON column types. Reading is
unchanged for a column without a handler, so the type you declare must be one the property is read
from. The costs and limits of [an extension](#extend-the-type-mapping) apply.

## My own key generator

**When.** The keys the library makes (`GuidV7KeyGenerator`, `PrefixedStringKeyGenerator`) do not have the
shape you want, for instance a date in front.

<!-- compiled: Extending15 -->
```cs
/// <summary>Keys that sort by day, then by time: "inv_20261219_" and 32 hexadecimal characters.</summary>
public sealed class DatedKeys : KeyGenerator<string>
{
    public override string NewKey(ColumnDescriptor column)
        => $"inv_{DateTime.UtcNow:yyyyMMdd}_{Guid.CreateVersion7():N}";
}

[Table("Invoices")]
public class Invoice
{
    [Column(IsKey = true, KeyGenerator = typeof(DatedKeys), Length = 50)]
    public string Id { get; set; } = null!;

    [Column(Length = 18, Decimals = 2)]
    public decimal Total { get; set; }
}
```

<!-- compiled: Extending16 -->
```cs
services.AddSqlServerDatabase(o => o.ConnectionString = connectionString);

await using var provider = services.BuildServiceProvider();
var invoices = provider.GetRequiredService<IDatabase>().Table<Invoice>();

await invoices.DropTableIfExists();
await invoices.CreateTable();

var invoice = new Invoice { Total = 10m };
await invoices.Insert(invoice);
await invoices.BulkInsert([new Invoice { Total = 20m }]);

Console.WriteLine($"{invoice.Id.StartsWith("inv_")} {invoice.Id.Length}");                  // True 45
Console.WriteLine((await invoices.Query()).All(i => i.Id.StartsWith("inv_")));              // True
Console.WriteLine((await invoices.NewKey()).StartsWith("inv_"));                          // True
```

**Behaviour.**

- **DDL.** Unchanged: the generator does not declare the column. Keep what it returns within `Length`.
- **Insert and bulk insert.** Each key of the column is generated, written to the property and sent.
  `NewKey()` of the table uses the same generator.
- **Parameters and reads.** Unchanged.
- **Null.** A value set before the insert is replaced when the key source is the generator. A key the caller
  supplies, with a generator named, is generated only when the property is empty
  ([Keys](keys.md)).

**Cost and limits.** One call per generated key. A generator is made once per database, with its public
parameterless constructor; a generator of any key type, or one made from the container, is named in code
with `Generated<TGenerator>()`. The key type must fit the column or its stored type, or the table is
refused when it is described. More: [Keys](keys.md#key-generators).

## Another table

**When.** The same entity lives in more than one table, or its table is not known when you write the
class: an archive, a table per tenant or per month, a staging table filled before a swap, an
application whose database names its tables differently. `[Table]` gives the declared table; a view
or a mapping gives another one, for every operation that names a table.

<!-- compiled: Extending17 -->
```cs
[Table("Ledger")]
public class LedgerEntry
{
    [Column(IsKey = true)]
    public int Id { get; set; }

    [Column(Length = 50)]
    public string Customer { get; set; } = "";

    [Column(Length = 18, Decimals = 2)]
    public decimal Total { get; set; }
}
```

<!-- compiled: Extending18 -->
```cs
services.AddSqlServerDatabase(o => o.ConnectionString = connectionString);
services.AddSqlServerDatabase("tenant", o => o.ConnectionString = connectionString)
    .MapTable<LedgerEntry>("TenantLedger");                // this database keeps its entries there

await using var provider = services.BuildServiceProvider();
var database = provider.GetRequiredService<IDatabase>();
var tenant = provider.GetRequiredKeyedService<IDatabase>("tenant");

var current = database.Table<LedgerEntry>();                   // the table of [Table]
var archive = database.Table<LedgerEntry>("LedgerArchive");    // a table named at run time

foreach (var table in new[] { current, archive, tenant.Table<LedgerEntry>() })
{
    await table.DropTableIfExists();
    await table.CreateTable();
}

await current.Insert(new LedgerEntry { Customer = "Ada", Total = 10m });
await current.Insert(new LedgerEntry { Customer = "Bob", Total = 20m });
await tenant.Table<LedgerEntry>().Insert(new LedgerEntry { Customer = "Cy", Total = 30m });

// Move the entries to the archive, in one transaction
await using (var session = await database.BeginTransaction())
{
    var from = session.Table<LedgerEntry>();
    var to = session.Table<LedgerEntry>("LedgerArchive");

    var entries = await from.Query();
    await to.BulkInsert(entries);                          // the archive numbers its own rows
    foreach (var entry in entries)
        await from.Delete(entry);

    await session.Commit();
}

Console.WriteLine((await current.Query()).Count);                                              // 0
Console.WriteLine(string.Join(" ", (await archive.Query()).Select(e => e.Customer).Order()));  // Ada Bob
Console.WriteLine((await tenant.Table<LedgerEntry>().Query()).Single().Customer);              // Cy
```

**Which table.** The first line that applies:

| The operation | Its table |
|---|---|
| goes through a view that names one: `Table<T>(name, schema)` | that name, in that schema or the server's default one |
| runs on a database that maps the type: `MapTable<T>(name, schema)` | the mapped name, in that schema or the server's default one |
| otherwise, the type has `[Table(name, Schema = ...)]` | that name and schema |
| otherwise | the name of the type, in the server's default schema |

A view without a name, `Table<T>()`, is the default table: the mapped one when there is a mapping.
Nothing is inherited from one line to another: a view or a mapping without a schema does not take the
schema of `[Table]`.

**Behaviour.**

- **Operations.** A view has `TableExists`, `CreateTable`, `CreateTableIfRequired`, `DropTable`,
  `DropTableIfExists`, `Insert`, `BulkInsert`, `Update`, `UpdateColumn`, `Delete`, `DeleteKey`,
  `Query`, `QueryStream`, `QuerySingle`, `QueryKey`, `QueryKeys`, `Exists`, `BuildSelectStatement`
  and `NewKey`. Each does what the operation of the same name does elsewhere, with the type handlers,
  the type mapper, key generation and identity write-back of the database, and takes an optional
  `CancellationToken` last.
- **Connection and transaction.** A view of a session runs on that session's connection, in its transaction if
  it has one; no operation takes another one. Make the views from the session of the unit of work. A view
  of an `IDatabase` opens a connection for each operation, and has no transaction.
- **Mapping.** `MapTable` belongs to one database, named ones included, applies to that type exactly
  (not to a type that derives from it) and is given once. It applies to every session of that database,
  also one made with `database.Use(connection)`.
- **Names.** A name is one identifier: a dot is part of it, and the schema is the other argument. It
  is quoted for the server, whatever it holds. A blank name or schema is an `ArgumentException`;
  `null` is the default schema.

**Cost and limits.**

- The statements of the default table of a type are built when first needed and kept with the command
  builder, so every view and database of that builder shares them. The builder is asked for each one
  once: text that depends on something that changes (a current tenant, a setting read at run time) is
  not asked for again.
- A view of a table named at run time builds its own statements and keeps them, so keep a view you use
  repeatedly. The name is kept nowhere else: it enters no process-wide cache, whatever the number of
  tables. `MapTable` is resolved once, when the database first describes the type. Without a view or a
  mapping, nothing changes.
- **Raw SQL is never rewritten.** `Query<T>(sql)`, `Execute` and the others read the tables your SQL
  names. `BuildSelectStatement` on a view starts a statement on its table.
- **Foreign keys** keep referencing the table their attribute names: a second table of order lines
  still refers to `Orders`, not to a second table of orders. When the table has another name than the
  declared one, `CreateTable` names each `[ForeignKey]` constraint after the attribute's name and a
  hash of the table's, within 63 bytes, because a server takes a constraint name once. A referenced
  table given without a schema is looked for as the server does it: SQL Server and PostgreSQL in the
  default schema, MySQL in the database of the table being created.
- **Schemas** are not created: `CreateTable` needs the schema to exist. On MySQL a schema is a
  database.
- **Lengths.** A table name holds 128 characters on SQL Server, 64 on MySQL and 63 bytes on
  PostgreSQL, which cuts a longer one without an error: two long names that start alike are then one
  table. The primary key constraint is named `PK_<table>` and counts against the same limit.
- Quoting keeps a name from being read as SQL, not from choosing a table. When a name comes from user
  input, check that this user may reach that table.
- A view of another table needs a command builder that derives from `RelationalCommandBuilder`, as
  those of the three providers do: see
  [Implementing a provider](providers/implementing-a-provider.md).

## A related engine

**When.** The server speaks nearly the SQL of SQL Server, MySQL or PostgreSQL, through the same driver, and a
few things differ. The three command builders are public: derive one, override what differs, and register it.

<!-- compiled: Extending19 -->
```cs
services.AddMySqlDatabase(o => o.ConnectionString = connectionString,
    _ => new DerivedMySqlCommandBuilder());
```

`DerivedMySqlCommandBuilder` overrides a statement, a column type and a key rule of `MySqlCommandBuilder`. This
one overrides the column type of `json`, which MariaDB has no type for:

<!-- compiled: Extending20 -->
```cs
public class JsonAsLongTextCommandBuilder : MySqlCommandBuilder
{
    // A column type: what MariaDB makes of json, which has no JSON type of its own.
    protected override string GetJsonColumnType(ColumnAttribute attribute)
        => attribute.Length <= 0 ? "longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_bin" : base.GetJsonColumnType(attribute);
}
```

It passes the MySQL integration suite on MySQL 8.4 (one excluded test, named in its project file); it was not
tested against MariaDB.

**Behaviour.** Everything the builder does not override is the provider's, bulk insert included. The handlers,
mappings and entity configurations of the database apply to it.

`Exists(filter)` and `QuerySingle(filter)` ask `GetQuerySingleStatement(table, filterType)`, which is the text
of `GetQueryStatement(table, filterType)` limited to one row where the provider knows how: `TOP (1)` on SQL
Server, `LIMIT 1` on PostgreSQL. A query your builder writes itself is left as it is; override
`GetQuerySingleStatement` too to limit it, or to take the limit away for an engine that spells it differently.

**Cost and limits.** The factory must return a new builder for each database: create one per database, once,
since every instance is kept for the life of the process, and an instance shared by two is refused when the
second database is resolved. A connection you give to `database.Use(...)` gets the handlers and the builder of that database. The whole class, what can be overridden and what to watch for:
[Implementing a provider](providers/implementing-a-provider.md#a-related-engine-derive-a-provider).

## Key rules

**When.** The server of a derived or own provider supplies keys the three providers do not, or does not supply
one they do. By default it supplies a single `int`, `long` or `Guid` key, and all but a `Guid` are read back.

<!-- compiled: Extending21 -->
```cs
public class ShortKeyCommandBuilder : SqlServerCommandBuilder
{
    // The server numbers a short key too.
    protected override bool IsServerSuppliedType(Type storedType)
        => storedType == typeof(short) || base.IsServerSuppliedType(storedType);
}
```

**Behaviour.** `IsServerSuppliedType` decides the default source of a key and whether `KeySource.Server` is
accepted on it; `HasIdentityReadBack` decides whether `Insert` reads the value back. The `INSERT`, the bulk
insert and `CREATE TABLE` follow.

**Cost and limits.** The rules are those of the provider, for every entity of the database; one column says
otherwise with [`KeySource`](keys.md#who-supplies-the-value). Both members, and what else a new type needs:
[Keys](keys.md#key-rules-a-provider-can-change).

## Upsert statements

**When.** The server writes "insert or update" differently, or a provider of your own has `Upsert` and
`InsertIfNotExists` to offer. A builder that writes neither refuses both with `NotSupportedException`; a
builder derived from a provider has the statements of that provider.

**Behaviour.** Override `GetUpsertStatement` and `GetInsertIfNotExistsStatement`. Each takes an
`UpsertDescriptor`, built from the `match` and `insertOnly` of the call: `Table`, `Match`, the `Insert` and
`Update` columns, and `MatchesKey`. A statement is asked for once per pair of `match` and `insertOnly` columns.

The result each statement must give:

| Statement | Result |
| --- | --- |
| `Upsert`, matching the primary key | none |
| `Upsert`, another match | one row: the key columns, by name, as stored (none for a table without a key) |
| `InsertIfNotExists` | one row when the row was added, none otherwise; its first column is the identity to read back when the table has one, else `1` |

- Bind every column by `FormatParameterName(column.ParameterName)`. A match column of another match than the
  key is also bound as `UpsertDescriptor.SearchParameterName(column)`, typed as filters are. A string key
  that is not declared Unicode is bound there too, as `DbType.String`: its value parameter is
  `AnsiString`, which loses what the code page of the server does not hold.
- Several connections must be able to write the same new row without an error and without a second row.
- `Upsert` must never write a row the `match` did not name.

**Cost and limits.** The library runs a call again for a deadlock or a duplicate the three providers name.
Another builder is read by SQLSTATE, `23505` and `40P01`, and on a session its call is not run again. See
[Upsert and InsertIfNotExists](insert-update-delete.md#upsert-and-insertifnotexists).

## Another database engine

**When.** The engine is not SQL Server, MySQL or PostgreSQL, nor close to one of them. A provider is a subclass of
`RelationalCommandBuilder`, a `BaseDatabase` and a registration method. This one is the smallest that
runs; it is written against the PostgreSQL driver so that it can be tried as it is. Replace the driver
and the SQL with your engine's.

<!-- compiled: Extending22 -->
```cs
[Table("AcmeNotes")]
public class Note
{
    public int Id { get; set; }

    public string? Text { get; set; }
}

public static class AcmeDatabaseExtensions
{
    public static IDatabaseBuilder AddAcmeDatabase(this IServiceCollection services, Action<DatabaseOptions> configure)
        => services.AddDatabaseProvider(null, configure,
            () => new AcmeCommandBuilder(),
            (options, commandBuilder, logger) => new AcmeDatabase(options.ConnectionString!, options, logger, commandBuilder));
}

public class AcmeDatabase(string connectionString, DatabaseOptions options, ILogger logger, ICommandBuilder commandBuilder)
    : BaseDatabase(commandBuilder, options, logger)
{
    protected override async Task<DbConnection> CreateConnection()
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        return connection;
    }
}

internal sealed class AcmeCommandBuilder : RelationalCommandBuilder
{
    public override bool Support(DbConnection connection) => connection is NpgsqlConnection;

    protected override string QuoteIdentifier(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";

    protected override string CurrentSchemaExpression => "current_schema()";

    protected override string IdentityKeyDeclaration => " GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY";

    protected override string GuidKeyDeclaration => " DEFAULT gen_random_uuid() PRIMARY KEY";

    protected override string GetIdentityRetrieval(TableDescriptor table, ColumnDescriptor identity) => $" RETURNING {identity.NameFormatted}";

    protected override string GetJsonColumnType(ColumnAttribute attribute) => "text";

    // Only some types here; a type that returns null needs a TypeName.
    protected override string? MapClrType(Type type, ColumnDescriptor column)
        => type == typeof(int) ? "integer"
            : type == typeof(long) ? "bigint"
            : type == typeof(bool) ? "boolean"
            : type == typeof(string) ? "text"
            : type == typeof(Guid) ? "uuid"
            : null;

    // The simplest bulk path: one INSERT for each row. Use the engine's bulk API when it has one.
    protected override async Task WriteBulkAsync(BulkWrite write, CancellationToken cancellationToken)
    {
        var rows = write.Rows;
        if (!rows.HasRows)
            return;

        // All rows or none: a transaction of our own when the caller gave none. Disposed without
        // a commit, it is rolled back.
        await using var own = write.Transaction is null ? await write.Connection.BeginTransactionAsync(cancellationToken) : null;

        // ADO.NET on write.Connection: an operation of the library on it is refused meanwhile.
        await using var command = write.Connection.CreateCommand();
        command.Transaction = write.Transaction ?? own;
        command.CommandTimeout = write.TimeoutSeconds;
        command.CommandText = $"INSERT INTO {write.Table.NameFormatted} ({string.Join(',', write.Columns.Select(c => c.NameFormatted))}) "
            + $"VALUES ({string.Join(',', write.Columns.Select((_, i) => $"@p{i}"))})";

        // Forward only, one row at a time: column i of the reader is write.Columns[i].
        while (await rows.ReadAsync(cancellationToken))
        {
            command.Parameters.Clear();
            for (var i = 0; i < write.Columns.Count; i++)
            {
                var parameter = command.CreateParameter();
                parameter.ParameterName = $"p{i}";
                parameter.Value = rows.GetValue(i);   // stored value, or DBNull
                command.Parameters.Add(parameter);
            }

            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        if (own is not null)
            await own.CommitAsync(cancellationToken);
    }
}
```

<!-- compiled: Extending23 -->
```cs
services.AddAcmeDatabase(o => o.ConnectionString = connectionString);

await using var provider = services.BuildServiceProvider();
var notes = provider.GetRequiredService<IDatabase>().Table<Note>();

await notes.DropTableIfExists();
await notes.CreateTable();

var note = new Note { Text = "first" };
await notes.Insert(note);
await notes.BulkInsert([new Note { Text = "second" }]);

var all = await notes.Query();
Console.WriteLine($"{note.Id} {all.Count}");        // 1 2
```

**Behaviour.**

- **DDL.** From `MapClrType`, `GetJsonColumnType` and the two key declarations.
- **Insert, update and parameters.** The shared statements, with your quoting. Override
  `PrepareParameter` for what the driver needs.
- **Bulk insert.** Yours, in `WriteBulkAsync`, which reads the rows as they are written
  ([the contract](providers/implementing-a-provider.md#the-bulk-write-bulkwrite)). They hold stored values:
  type handlers have already converted them. `ColumnDescriptor.DeclaredType` is the column type a property or
  a handler named.
- **Reads.** The shared readers.
- **Null.** `DBNull` in the rows and parameters.

**Cost and limits.** This sample omits most types, the temporal adjustments and a real bulk load.
Type handlers work with it because the command builder derives from `RelationalCommandBuilder`. The
checklist and the shared tests are in [Implementing a provider](providers/implementing-a-provider.md).
