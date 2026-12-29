# Bulk insert

`BulkInsert` writes many rows with the provider's bulk path: `SqlBulkCopy` on SQL Server, binary `COPY` on
PostgreSQL, and `MySqlBulkCopy` or multi-row `INSERT` statements on MySQL
([which one](providers/mysql.md#bulk-insert)). It is on the view of a table, `Table<T>()`, of a database or of a
[session](sessions.md); `IDatabase` has no `BulkInsert` of its own. The examples write this table:

<!-- compiled: BulkInsert0 -->
```cs
[Table("Reading")]
public sealed class Reading
{
    public int Id { get; set; }

    [Column(Name = "Sensor", Length = 10)]
    public string Sensor { get; set; } = string.Empty;

    [Column(Name = "Value")]
    public int Value { get; set; }
}
```

<!-- compiled: BulkInsert1 -->
```cs
await using var session = await database.OpenSession();

var rows = Enumerable.Range(0, 100_000)
    .Select(i => new Reading { Sensor = "s" + (i % 10), Value = i });   // lazy: one object at a time

await session.Table<Reading>().BulkInsert(rows);
```

`session.Table<Reading>("ReadingStaging").BulkInsert(rows)` writes the same way into
[another table](extending.md#another-table), in the transaction of the session.

## Speed

From [`benchmarks/README.md`](../../benchmarks/README.md#bulk-insert), 7.1.0, SQL Server 2022 in a container, the first
of two passes of `BulkInsertBenchmarks` on one machine (read the numbers as relative; the page has the conditions and
the error bars):

| Rows | cl2j.Database `BulkInsert` | Hand-written `SqlBulkCopy` | The same, in a transaction |
|---:|---:|---:|---:|
| 10,000 | 40.8 ms, 6.89 MB | 22.4 ms, 7.07 MB | 23.6 ms, 7.07 MB |
| 100,000 | 183 ms, 68.7 MB | 172 ms, 67.4 MB | 170 ms, 67.4 MB |
| 1,000,000 | 1.15 s, 687 MB | 1.47 s, 649 MB | 1.52 s, 649 MB |

The second pass: 29.9 ms, 186 ms and 1.14 s for `BulkInsert`, against 24.4 ms, 167 ms and 1.47 s for the hand-written
copy and 23.6 ms, 169 ms and 1.45 s for the one in a transaction. The hand-written copy builds a `DataTable` first and
`BulkInsert` streams the rows. The last column has `SqlBulkCopyOptions.UseInternalTransaction`, which `BulkInsert`
uses when the connection has no transaction: it is the like-for-like baseline.

- **10,000 rows.** 7.0 is slower than the hand-written copy in both passes, and than 6.7.0 was (23.1 and 22.7 ms).
  A separate probe (a throwaway program, 120 interleaved rounds per variant, not part of the repository) measured
  why: once warm, about 3 ms more than the hand-written copy, of which about 1.4 ms is reading the rows through a
  `DbDataReader` instead of a `DataTable`, 1.2 ms the internal transaction, and 0.6 ms the `SELECT @@TRANCOUNT` round
  trip and the rest. The first calls of a process cost more, about 10 ms in the probe, consistent with JIT tiering (not
  profiled), and the benchmark, with one warm-up and five iterations, measures those first calls.
- **100,000 rows.** The errors of the runs (45 to 235 ms) are as large as the differences.
- **1,000,000 rows.** Equal in the first pass (errors of 665 and 255 ms) and 22 percent faster in the second (1.17 s
  against 1.51 s, errors of 84 and 43 ms); 1.15 and 1.29 s against 1.52 and 1.49 s in two earlier passes. Faster in
  three of four passes, equal in one.
- **What the transaction buys.** A copy that fails or is cancelled writes nothing. In the probe, a copy of 100,000 rows
  cancelled 10 to 40 ms after it started left 10,000 to 61,000 rows through a `DataTable` with the default options (the
  6.7.0 path), and none with the internal transaction. A source that throws leaves no row in either case.

**Performance: `BulkInsert` against `Insert` in a loop.** Each `Insert` is a statement and a round trip. The one
figure the benchmarks hold for it is a single row on a database: 1.74 ms and 10.85 KB, with the pooled open of the
connection included ([Insert: one row](../../benchmarks/README.md#insert-one-row)). Ten thousand of them in a loop is
10,000 × 1.74 ms, about 17 seconds: that is arithmetic from two measured numbers, not a measurement, and a
loop on one [session](sessions.md) pays no open per call, by an amount nobody measured. The same 10,000 rows took
29.3 ms through `BulkInsert` in the table above. No benchmark runs the loop itself, so this page gives no ratio:
the order of magnitude is the point, and the loop is only worth keeping where a row must be inserted one at a
time (to read its identity back, for example: `BulkInsert` returns none).

**Performance: memory.** The bytes allocated for each row do not grow with the number of rows: about 725 B per row at
10,000 rows and 720 B at 100,000 and at 1,000,000. Measured with BenchmarkDotNet's `MemoryDiagnoser` on the `BulkInsert` of the
repository's benchmarks (a list of objects with four written columns), against SQL Server in a container, in a
Release build under WSL. MySQL and PostgreSQL were not measured.

## Keys

The same key rules as [`Insert`](insert-update-delete.md#insert):

- A key the server supplies is **left out**: by default a single `int`, `long` or `Guid` key column
  (a [provider can change](keys.md#key-rules-a-provider-can-change) which). Nothing is returned: a bulk insert
  gives you no identities. A [composite key](keys.md#composite-keys) has no such column: every one of its
  columns is sent.
- A `string` key the caller supplies is sent as is.
- The values of a [key generator](keys.md#key-generators) are generated for every row (and
  **overwrite** any value you set), then written to the entities you passed, each one as its row is read. A caller
  key with a generator is sent as set.

### An entity with nothing to write

An entity whose only column is a key the server supplies has no value to send. `BulkInsert` then stores one row
for each item, made of the defaults of the table, on every provider: `INSERT INTO t DEFAULT VALUES` on SQL Server
and PostgreSQL, `INSERT INTO t () VALUES ()` on MySQL (see `InsertDefaultsClause`). Each row gets its own
identity, which is not returned. This is not the provider's bulk path (`SqlBulkCopy`, `COPY`,
`MySqlBulkCopy`): the library sends up to 1,000 such statements at a time. Like any bulk insert it is all or
nothing: the items are counted before anything is written, so a source that fails stores nothing, and without a
transaction of yours the rows are written in one of their own.

## Lazy sequences

The rows are streamed. A lazy `IEnumerable<T>` is read **once, during the write**, one item at a time, as the
provider asks for rows: the library does not copy the whole sequence first, and you do not have to split a
large source to keep it out of memory. It follows that:

- Your code runs while the write is under way: the source, a key generator, a type handler, a property getter.
  See [what it must not do](#using-the-connection-while-it-is-written).
- After a failure, only the items that were read have keys.
- A `null` `items` argument is an `ArgumentNullException`. A `null` element is not a row: the bulk insert fails
  when it reaches it, as it does when the source throws.

A command builder of your own that is not a `RelationalCommandBuilder`, or that implements
`ICommandBuilder.BulkInsert` itself, is handed the items as a collection: the sequence is then read in full
first.

## Using the connection while it is written

The connection of the session belongs to the write until the bulk insert returns. **Any cl2j.Database operation on it**, from
the source or from another thread, throws `InvalidOperationException` (`A bulk insert is writing on this
connection; the source should read its data first or use another connection.`). That includes another
`BulkInsert`, and the `Commit` and `Rollback` of a session on that connection. Disposing a session that owns the
connection logs the error and does nothing: dispose it again once the bulk insert is over. `NewKey` sends
nothing and is not refused. So read your data first:

<!-- compiled: BulkInsert2 -->
```cs
await using var session = await database.OpenSession();

var readings = await session.Table<Reading>().Query();                    // read first, then write
await session.Table<Reading>("ReadingStaging").BulkInsert(readings);
```

or read the source from another session.

**Raw ADO.NET commands on that connection are not covered by this check.** Do not send one from the source:

| Provider | A command sent from the source on the connection being written |
|---|---|
| SQL Server | `InvalidOperationException` when the copy has a transaction the command does not carry; **hangs** when SqlClient accepts it (your transaction on the command, `TransactionScope`, `EnlistTransaction`): see below |
| PostgreSQL | `NpgsqlOperationInProgressException` |
| MySQL, `MySqlBulkCopy` | `InvalidOperationException` |
| MySQL, `INSERT` statements | answered when the command carries the caller's transaction; `InvalidOperationException` when the caller has none |

On SQL Server, without a transaction of yours the copy runs in one of its own, which your command cannot carry:
the driver refuses it, and the bulk insert fails with that exception (`BulkInsertStreamingTests`). With your
transaction on the command, or on a connection in a `TransactionScope` or an `EnlistTransaction`, the command is
accepted and **did not return**: it was still waiting after 45 s with a command timeout of 10 s. These hanging
cases, and the refusal of a command that leaves your transaction out, were observed against SQL Server 2022 with
`Microsoft.Data.SqlClient` 6.1.8; no test pins them.

## Failures and cancellation

**Without a transaction of yours, a bulk insert writes all of its rows or none**, on the three providers: when
the source throws, when the server refuses a row and when the token is cancelled during the write. The
exception of a source is the one you get, and the connection stays usable.

- **SQL Server.** Without a caller's transaction, the copy runs in a transaction of its own. It does not when
  the connection is already in one (a `TransactionScope`, or `EnlistTransaction`): the rows are then part of
  that transaction, and go when it rolls back. The provider asks the server with `SELECT @@TRANCOUNT`, one more
  round trip, on a connection you hand over or keep (`Use`, a session) and under a `TransactionScope`. On a
  connection opened for the call with no ambient transaction, there is nothing to ask and it does not.
- **MySQL.** The provider begins a transaction and commits it after the last row.
- **PostgreSQL.** The `COPY` is one statement.

A MySQL or PostgreSQL bulk insert inside a `TransactionScope` is not tested.

**With your transaction, roll it back** after a failure or a cancellation; after the rollback nothing is left,
on the three providers. Before the rollback, what the transaction holds differs:

| Provider | The source threw | Cancelled during the write |
|---|---|---|
| SQL Server | no row visible | the rows already sent are visible |
| MySQL, `INSERT` statements | the statements already sent (1,000 rows each) stay visible | the statements already sent stay visible |
| MySQL, `MySqlBulkCopy` | the rows read before the failure stay visible | no row visible |
| PostgreSQL | the transaction is aborted (`25P02`): it must be rolled back | the transaction is aborted |

The tests check the state after the rollback, and the `MySqlBulkCopy` cancellation before it. The other cells
were observed while the feature was written; no test pins them.

A cancelled bulk insert throws `OperationCanceledException` (or `TaskCanceledException`, which derives from it),
the source is read no further, and the connection stays open. The tests cancel from inside the source, between
two rows; a token cancelled at another moment is not tested
(see also [PostgreSQL](providers/postgresql.md#bulk-insert)).

## Timeout

The timeout comes from the `DatabaseOptions.BulkInsertTimeout` of the database or session that runs the
operation:

`Table<T>().BulkInsert` of a database, or of a session (`OpenSession`, `BeginTransaction`, `Use`), uses the options of that
database, whatever opened the connection.

| `BulkInsertTimeout` | Timeout used |
|---|---|
| a value | that value, rounded up to whole seconds |
| not set | the connection's `Connection Timeout` |
| `TimeSpan.Zero` | unlimited |

(`BulkInsertTimeoutTests`, `BulkWriteTests`.) With MySQL's `INSERT` statements, the timeout applies to each
statement, not to the whole bulk insert.

## What it is not

- On SQL Server, `SqlBulkCopy` runs without `FireTriggers` and `CheckConstraints`: it does not fire triggers or
  check constraints (Microsoft's documented behaviour; it is not covered by a test here).
- Nothing is returned.
- It takes a `CancellationToken`; a session carries its transaction, see [Transactions](transactions.md).
- Null values are written as SQL `NULL`, including a JSON column (`Insert` writes the text `null` there; both
  read back as `null`). See [JSON columns](json-columns.md).
