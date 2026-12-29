# Insert, update and delete

Every operation on an entity is on the view of its table, `database.Table<T>()`, or on the same view of a
[session](sessions.md). The examples use these two tables:

<!-- compiled: InsertUpdateDelete1 -->
```cs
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

[Table("Counter")]
public class Counter
{
    public int Id { get; set; }

    [Column(Length = 20)]
    public string Label { get; set; } = string.Empty;
}
```

<!-- compiled: InsertUpdateDelete2 -->
```cs
var customers = database.Table<Customer>();
await customers.CreateTableIfRequired();

var customer = new Customer { Name = "Ada", CreatedAt = DateTimeOffset.UtcNow };
await customers.Insert(customer);                      // customer.Id is the server's number

customer.Email = "ada@example.com";
await customers.Update(customer);                      // every column, WHERE on the key column(s)
await customers.UpdateColumn(customer, "Name", "Ada L.");   // one column; the key goes in the WHERE

await customers.Delete(customer);                      // by the key value(s) of the instance
await customers.DeleteKey(customer.Id);                // by key value
```

`Insert<TOut>` also returns the identity the server gave:

<!-- compiled: InsertUpdateDelete3 -->
```cs
await database.Table<Counter>().CreateTableIfRequired();
var id = await database.Table<Counter>().Insert<int>(new Counter { Label = "a" });     // the identity value
```

## Insert

- `Insert` sends every column **except** server-generated keys (`int`/`long` identity, `Guid`
  `NEWID()`). The keys a [key generator](keys.md#key-generators) makes are written onto the entity first, and
  an identity is written onto it after the insert. It returns the identity as an `object?`, null when there is
  none. See [Keys](keys.md).
- **A `[Column(Default = ...)]` is never used by the library's own `Insert`.** The statement lists every
  non-generated column, so a `null` is written as `NULL`; the `DEFAULT` only applies to rows inserted by other
  means. See [Edge cases](edge-cases.md#default-is-ddl-only).
- Values are parameters, never inlined; see [Parameters and the plan cache](parameters-and-plan-cache.md).
- `Insert<TOut>` also returns the identity, converted to `TOut`. `BulkInsert` does not read identities back.

## Update

- `Update(entity)` writes every non-key column and filters on the key column(s). Setting a property to
  `null` writes `NULL`: the whole entity is what you send, there is no change tracking and no
  concurrency token. Two writers updating the same row overwrite each other.
- `Update` on an entity with no key does not produce valid SQL (`Incorrect syntax near 'WHERE'`).
- `UpdateColumn(entity, "Column", value)` writes a single column.
  - The column must exist on the entity and must not be a key column; otherwise `ArgumentException`.
  - Pass the column name with its declared case: the statement is built case-sensitively.
  - **A non-nullable `DateTimeOffset` column given `null` is stamped with the current UTC time.** A
    `DateTimeOffset?` given `null` is set to `NULL`. This is the one place the library writes "now" for you
    (`UpdateColumn_with_no_value_for_a_timestamp_stamps_the_current_time`).
- `Update`, `Delete` and `DeleteKey` return the number of rows changed, as an `int`; `UpdateColumn` returns nothing. An update that
  matches no row is not an error: check that number, or use `Execute` (it returns the affected count) with SQL
  of your own, when you need to know.

## Delete

- `DeleteKey(key)` needs exactly one key column. `Delete(entity)` works with a composite key.
- Deleting a key that does not exist is not an error.
- To delete by something other than the key, use SQL: `Execute("DELETE FROM [T] WHERE ...", param)` returns
  the number of rows removed.

## Upsert and InsertIfNotExists

Since 7.1, two operations write a row that may already be there, in one call that several connections can
make at the same time:

| Call | The row is absent | The row is there |
| --- | --- | --- |
| `Upsert(item)` | added | written |
| `InsertIfNotExists(item)` | added, `true` | left as it is, `false` |

Use `Insert` when a row that is already there is an error, `Update` when an absent one is, and these two
otherwise. Reading first and then choosing between `Insert` and `Update` lets another connection write in
between.

<!-- compiled: InsertUpdateDelete5 -->
```cs
[Table("Setting")]
public class Setting
{
    [Column(IsKey = true, KeySource = KeySource.Caller, Length = 100)]
    public string Name { get; set; } = string.Empty;

    [Column(Length = 400)]
    public string Value { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }
}

[Table("Subscriber")]
public class Subscriber
{
    public int Id { get; set; }

    [Column(Length = 200, TypeName = "varchar(200)")]
    public string Email { get; set; } = string.Empty;

    [Column(Length = 100)]
    public string Name { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }
}
```

<!-- compiled: InsertUpdateDelete6 -->
```cs
var settings = database.Table<Setting>();
await settings.CreateTableIfRequired();

// Adds the row, or writes every column outside the key on the row that has that key
await settings.Upsert(new Setting { Name = "theme", Value = "dark", CreatedAt = DateTimeOffset.UtcNow });

// Adds the row only: false when the key is taken, and that row stays as it is
var added = await settings.InsertIfNotExists(new Setting { Name = "theme", Value = "light" });

// CreatedAt is written when the row is added, and kept afterwards
await settings.Upsert(new Setting { Name = "theme", Value = "light", CreatedAt = DateTimeOffset.UtcNow },
    insertOnly: x => x.CreatedAt);
```

The row is the one with the same primary key, composite keys included. `match` names another property, or
several (`x => new { x.Owner, x.Slot }`):

<!-- compiled: InsertUpdateDelete7 -->
```cs
var subscribers = database.Table<Subscriber>();
await subscribers.CreateTableIfRequired();
await database.Execute("CREATE UNIQUE INDEX [ux_Subscriber_Email] ON [Subscriber] ([Email])");

var subscriber = new Subscriber { Email = "ada@example.com", Name = "Ada", CreatedAt = DateTimeOffset.UtcNow };
await subscribers.Upsert(subscriber, match: x => x.Email, insertOnly: x => x.CreatedAt);
// subscriber.Id is the number of the row, whether it was added or found
```

- **`match` needs a unique index** on exactly those columns. The library does not create it, nor check
  that it is there: PostgreSQL refuses a call without one; SQL Server does not, and throws only when
  `Upsert` finds two rows, before it writes.
- **On SQL Server, declare a `varchar` column you match on**, as `Email` above: it is the type the
  library creates for a string. Undeclared, the value is compared as `nvarchar`, the index is scanned
  under range locks, and calls made at the same time can deadlock.
- **On SQL Server, a column you match on whose values come from people is `TypeName = "nvarchar(n)"`**, not
  `varchar`: a `varchar` column stores a character it does not hold as another one, and the same value no longer
  finds its row ([which characters](type-mapping.md#strings-are-varchar-not-nvarchar)). The same goes for a string key.
- **What an update writes:** every column except the primary key, the `match` columns and the
  `insertOnly` columns. When none is left, `Upsert` leaves the row as it is.
- **A value the library generates** (see [Keys](keys.md#key-generators)) is kept when the key has one and
  there is no `match`. With `match`, a new key is made for the insert, and the row that was found keeps
  its own: it is read back onto the item.
- After `InsertIfNotExists` answers `true`, the item holds what `Insert` would give it. After `false`, it
  is as it was.
- A counter, or any value computed from the stored one, stays SQL of your own.

What is refused:

| Call | Exception |
| --- | --- |
| A `match` value is null: it would match no row, and each call would add one | `ArgumentException` |
| `match` or `insertOnly` is not a property, or several, or names one that is not a column | `ArgumentException` |
| No key and no `match` | `InvalidOperationException` |
| `match` on a key the server supplies (identity, server `Guid`): use `Insert` and `Update` | `NotSupportedException` |
| MySQL: a `match` other than the primary key, or a table whose key the server supplies | `NotSupportedException` |
| Another unique index already holds a value of the row | the server's error, a `DatabaseException` on MySQL |

**MySQL** updates the row of whatever unique index conflicts, and gives no way to choose. So the library
matches the primary key only, and fails a call that would write another row, without writing it (see
[MySQL](providers/mysql.md#upsert-and-insertifnotexists)).

**Deadlocks and duplicates.** Calls made at the same time can still end one another: on SQL Server when
`match` is not the primary key, on PostgreSQL when the table has a second unique index, and on MySQL with
a deadlock of the engine. The server then writes nothing for the call it ended, and a call on the database
runs it again: up to five runs for a deadlock, and once more for a duplicate on PostgreSQL. A session from
`OpenSession` does so on PostgreSQL only: on SQL Server and MySQL its connection may hold a transaction
begun by hand, which the deadlock ends, so the error reaches you. In a transaction, a session's or an
ambient one, and on a connection given to `Use`, it reaches you too: run the whole transaction again. A
deadlock with other statements of yours stays possible.

## Another table

The same operations on a table of your choosing take a name, and a schema if it is not the default one:

<!-- compiled: InsertUpdateDelete4 -->
```cs
var archive = database.Table<Customer>("CustomerArchive");
await archive.CreateTableIfRequired();
await archive.Insert(new Customer { Name = "Grace", CreatedAt = DateTimeOffset.UtcNow });

var counters = database.Table<Counter>("CounterArchive");
await counters.CreateTableIfRequired();
var counterId = await counters.Insert<int>(new Counter { Label = "b" });
```

The view has `Insert`, `Insert<TOut>`, `Update`, `UpdateColumn`, `Delete`, `DeleteKey`, `Upsert` and `InsertIfNotExists`, with the rules
above. An identity is written back onto the entity as usual: inserting an entity that came from another table
gives it the new table's number. See [Another table](extending.md#another-table).

## Concurrency and consistency

There is no unit of work. Each call on a database is its own connection and its own statement. To make several
writes succeed or fail together, use a [transaction](transactions.md): `database.BeginTransaction()` runs
every `Table<T>()` write of its session in one transaction without passing it on each call.
