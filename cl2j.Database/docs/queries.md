# Queries

All queries return `List<T>`, `T?`, `bool` or, for the streaming ones, `IAsyncEnumerable<T>`, and map rows with the generated reader (see
[Entities and attributes](entities-and-attributes.md)). `IDatabase` opens a connection per call; the same
methods exist on a `DbConnection`.

## By example

```cs
var all = await database.Query<Customer>();                             // every row
var ada = await database.Query<Customer>(new { Name = "Ada" });         // WHERE [Name] = @Name
var both = await database.Query<Customer>(new { Name = "Ada", Email = "ada@example.com" }); // AND
var one = await database.QuerySingle<Customer>(new { Id = id });        // first row, or null
bool there = await database.Exists<Customer>(new { Id = id });
```

- The properties of the anonymous object become equality tests, combined with `AND`. Values are
  parameters. A `string` is sent as `nvarchar`, even against a `varchar` key: see
  [Anonymous parameters and varchar keys](parameters-and-plan-cache.md#anonymous-parameters-and-varchar-keys).
- The property names must match **column names** (the `[Column(Name = ...)]` name when there is one).
- **There is no `LIKE`, range, `OR` or `IN` in a query by example.** Use SQL for those.
- **A `null` property matches nothing.** `new { Name = (string?)null }` becomes `= NULL`, which is never
  true. Write `WHERE [Name] IS NULL` yourself. (A `null` example object, `Query<T>((object?)null)`, returns every
  row; a bare `null` literal binds to the SQL overload and throws.)
- `Exists` returns `true` when at least one row matches.

## By key

```cs
await using var connection = await database.CreateConnection();
var one = await connection.QueryKey<Customer>(id);          // connection only; null when absent
var some = await connection.QueryKeys<Customer>(ids.Cast<object>());
var some2 = await database.QueryKeys<Customer>(ids);        // IDatabase: IEnumerable<string>
```

See [Keys](keys.md#reading-and-deleting-by-key) for the single-key requirement and the batching.

## Raw SQL

```cs
var cheap = await database.Query<Product>(
    "SELECT * FROM [Product] WHERE [Price] < @max ORDER BY [Name]", new { max = 20m });

var one = await database.QuerySingle<Product>("SELECT TOP 1 * FROM [Product] WHERE [Name] = @n", new { n = "x" });
```

- Parameters come from an anonymous object (or any object whose properties are the parameter names).
- Column names in the result are matched to properties **by name**; extra columns are ignored, and a column
  the class needs but the `SELECT` leaves out throws an error that names it.
- The statement may select from any table, view or expression, so a class can be a read model for a
  query that has nothing to do with `[Table]`.

### Let the library write the column list

`BuildSelectStatement<T>(sql)` returns the `SELECT` the library would build for `T`, followed by your own text:

```cs
var sql = await database.BuildSelectStatement<Customer>("WHERE [CreatedAt] > @since ORDER BY [CreatedAt] DESC");
var recent = await database.Query<Customer>(sql, new { since = DateTimeOffset.UtcNow.AddDays(-7) });
```

On a connection it is synchronous: `connection.BuildSelectStatement<Customer>("WHERE ...")`.

Raw SQL is never rewritten: it reads the table it names, whatever `MapTable` says. To start a statement on
[another table](extending.md#another-table), ask its view:

```cs
var archive = database.Table<Customer>("CustomerArchive");
var sql = await archive.BuildSelectStatement("WHERE [CreatedAt] > @since");
var recent = await database.Query<Customer>(sql, new { since = DateTimeOffset.UtcNow.AddDays(-7) });
```

## Streaming

`Query` reads every row into a list before it returns. For a large result (an export, a report, a batch job)
`QueryStream<T>` hands the rows over **one at a time, while the reader is still reading**: memory stays flat
whatever the size of the result, and the first rows arrive before the query is done. Since 6.7.0.

```cs
await foreach (var order in database.QueryStream<Order>("SELECT * FROM [Order] ORDER BY [Id]"))
    await Export(order);

await foreach (var customer in database.QueryStream<Customer>(new { Name = "Ada" }))   // by example
    Console.WriteLine(customer.Id);

await foreach (var customer in database.QueryStream<Customer>(cancellationToken))     // every row
    ...
```

The overloads mirror `Query`: no argument, an example object, or SQL with parameters. On `IDatabase` they take
a trailing `CancellationToken`; on a `DbConnection` they also take an optional `DbTransaction`
(`connection.QueryStream<Order>(sql, param, cancellationToken, transaction)`). Cancel either by passing the
token or with `.WithCancellation(token)`; the enumeration then throws `OperationCanceledException`.

**The connection and the reader stay open for the whole enumeration.** They are released when it ends, in
every way it can end: the last row, a `break` or `return` out of the loop, an exception, or a cancellation.
`await foreach` does this for you; if you drive the enumerator by hand, dispose it. An enumerator that is
abandoned keeps its connection, and the pool eventually runs dry.

- **`IDatabase.QueryStream`** opens a connection when the enumeration starts and disposes it when it ends. Do not
  keep the stream around between requests. The three `QueryStream` members have default implementations on the
  interface so that a class that implemented `IDatabase` before streaming existed keeps compiling; the default
  does not stream, it buffers the result of the matching `Query` overload and yields it. `BaseDatabase`, and so
  every provider database, streams for real.
- **`DbConnection.QueryStream`** uses the connection you give it, opens it if it was closed (like every
  `DbConnection` extension) and never closes it. While the loop runs, a reader is open on it: the
  connection cannot run another command from inside the loop (unless the provider supports multiple active
  result sets and the connection string turns them on). Collect what you need, or use a second connection.
- **Nothing runs until the first row is requested**, so a stream that is never enumerated costs nothing, and
  one enumerated twice runs the query twice.
- **Leaving early is cheap.** The command is cancelled before the reader is disposed, so the provider does not
  read the rest of a large result just to throw it away.
- **Failures** are logged and rethrown like any other `IDatabase` call, at the level of
  `DatabaseOptions.ExceptionLevel`; a cancellation you asked for is not a failure and is not logged.
  A column the type needs and the `SELECT` leaves out fails on the first row, naming the column; on an
  empty result nothing is read, so nothing fails, as with `Query`.
- Rows are read with the same row reader as `Query` (the generated one, or the run-time one), and the same
  mapping rules. `CommandBehavior.SequentialAccess` is not used: the readers look columns up by name, in the
  order of the type, which a sequential reader forbids.

## `Execute`

`Execute(sql, param)` runs any statement and returns the number of rows affected:

```cs
int deleted = await database.Execute("DELETE FROM [Customer] WHERE [CreatedAt] < @cutoff", new { cutoff });
```

## What is not here

No joins or LINQ (write the SQL), no paging helper, no multi-result sets, no change tracking. A column is always read with the **exact** type of the property:
see [Type mapping](type-mapping.md#reading-tables-the-library-did-not-create).

## Cancellation and transactions

The `DbConnection` methods have overloads taking a `CancellationToken` and an optional `DbTransaction`.
`IDatabase` methods take neither. See [Transactions](transactions.md).

A [table view](extending.md#another-table) takes the token as the last argument of each query, on a
connection or a database, and carries the transaction it was made with. `Query(filter)` refuses a
`CancellationToken` as its filter.
