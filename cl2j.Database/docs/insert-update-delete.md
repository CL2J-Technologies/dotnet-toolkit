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

The view has `Insert`, `Insert<TOut>`, `Update`, `UpdateColumn`, `Delete` and `DeleteKey`, with the rules
above. An identity is written back onto the entity as usual: inserting an entity that came from another table
gives it the new table's number. See [Another table](extending.md#another-table).

## Concurrency and consistency

There is no unit of work. Each call on a database is its own connection and its own statement. To make several
writes succeed or fail together, use a [transaction](transactions.md): `database.BeginTransaction()` runs
every `Table<T>()` write of its session in one transaction without passing it on each call.
