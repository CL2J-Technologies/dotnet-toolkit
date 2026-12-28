# Sessions

A session is **one connection, held for several operations**, with or without a transaction. It has the table
operations and the raw SQL operations of the database (`Table<T>()`, `Query`, `QuerySingle`, `QueryStream`,
`Execute`, `Sql(...)`) and every one of them runs on that connection, and in that transaction when there is one.
You do not pass the transaction on each call: the session carries it. The examples use two entities:

<!-- compiled: Sessions0 -->
```cs
public sealed class OrderKeys : KeyGenerator<string>
{
    private readonly PrefixedStringKeyGenerator prefixed = new("ord_");

    public override string NewKey(ColumnDescriptor column) => prefixed.NewKey(column);
}

[Table("Order")]
public sealed class Order
{
    [Column(Name = "Id", IsKey = true, KeySource = KeySource.Caller, Length = 36, KeyGenerator = typeof(OrderKeys))]
    public string Id { get; set; } = string.Empty;

    [Column(Name = "Total", Length = 18, Decimals = 2)]
    public decimal Total { get; set; }
}

[Table("Customer")]
public sealed class Customer
{
    [Column(Name = "Id", IsKey = true, Length = 36)]
    public string Id { get; set; } = string.Empty;

    [Column(Name = "Balance", Length = 18, Decimals = 2)]
    public decimal Balance { get; set; }
}
```

<!-- compiled: Sessions6 -->
```cs
await database.Table<Order>().CreateTableIfRequired();
await database.Table<Customer>().CreateTableIfRequired();
```

<!-- compiled: Sessions1 -->
```cs
await using var session = await database.BeginTransaction();

var order = new Order { Id = await session.Table<Order>().NewKey<string>(), Total = 10m };
await session.Table<Order>().Insert(order);
await session.Table<Customer>().UpdateColumn(customer, "Balance", customer.Balance - 10m);
var paid = await session.Sql($"SELECT * FROM [Order] WHERE [Total] >= {5m}").Query<Order>();

await session.Commit();
```

Use `await using` on every session. The end of the block is what closes the connection of a session that owns
it, and what rolls back a transaction that was not committed.

## Three ways to get one

| Call | Connection | Transaction | Disposing the session |
|---|---|---|---|
| `database.OpenSession()` | Opened from the pool by the database | None | Closes the connection. |
| `database.BeginTransaction(isolationLevel)` | Opened from the pool by the database | Begun on it, at the level asked for (`Unspecified` by default) | Rolls the transaction back if `Commit` or `Rollback` was not called, then closes the connection. |
| `database.Use(connection, transaction)` | **Yours**, opened by you or by another library | Yours, or none | **Releases the session only**: marks it disposed. Nothing is closed, committed or rolled back. |

<!-- compiled: Sessions2 -->
```cs
await using (var session = await database.OpenSession())            // no transaction
{
    var customers = await session.Table<Customer>().Query();
    var again = await session.Table<Customer>().QueryKey(id);        // same connection as the line above
}

await using (var session = await database.BeginTransaction(IsolationLevel.Serializable))
{
    await session.Table<Order>().Insert(order);
    await session.Rollback();                                        // or Commit(); neither is needed to dispose
}
```

- `Commit` and `Rollback` are valid only on a session from `BeginTransaction`. On a session from `OpenSession`
  or `Use` they throw `InvalidOperationException`: a `Use` session never ends a transaction it was given.
  After a `Commit` or a `Rollback` the session has no transaction, and every further operation throws
  `InvalidOperationException`: open another session.
- A transaction left uncommitted is rolled back when the session is disposed. A failure of that rollback is
  logged at `DatabaseOptions.ExceptionLevel`, not thrown, and the connection is closed all the same.
- `Transaction` and `Connection` are properties of the session, for [handing them to another
  library](#handing-the-connection-to-another-library).
- A failure while opening the connection or beginning the transaction closes the connection and is logged and
  rethrown; a cancellation by the caller is rethrown and not logged
  (`A_failure_to_open_a_session_is_logged_at_the_exception_level_and_rethrown`,
  `A_failure_to_begin_the_transaction_closes_the_connection_and_is_logged`,
  `A_BeginTransaction_cancelled_once_the_connection_is_made_closes_it_and_logs_nothing`).

Proven by `DatabaseSessionTests` (`OpenSession_holds_an_open_connection_without_a_transaction_and_closes_it_when_disposed`,
`BeginTransaction_begins_a_transaction_at_the_isolation_level_asked_for`,
`Commit_commits_and_dispose_then_closes_without_rolling_back`, `Dispose_without_commit_rolls_back_then_closes`,
`Rollback_rolls_back_and_dispose_does_not_roll_back_again`,
`A_rollback_failure_during_dispose_is_logged_at_the_exception_level_and_the_connection_is_still_closed`,
`Commit_and_Rollback_are_refused_on_a_session_without_a_transaction_of_its_own`,
`An_operation_after_Commit_is_refused_because_the_transaction_is_finished`) and, on SQL Server, MySQL and
PostgreSQL, by `SessionTestsBase` (`An_open_session_writes_without_a_transaction_and_closes_its_connection_when_disposed`,
`A_committed_transaction_persists_its_rows`,
`Disposing_a_transaction_session_without_commit_rolls_back_and_closes_the_connection`,
`An_explicit_rollback_discards_every_statement_of_the_transaction`,
`The_isolation_level_asked_for_reaches_the_server`,
`The_rows_a_session_table_writes_are_not_seen_from_another_connection_before_commit`). The isolation level is
read back from the server on each provider.

## One connection for several operations

An `IDatabase` operation opens a connection from the pool, runs one command and closes the connection. A
session opens one connection and runs every operation on it. So:

- Several operations on a session **reuse one connection** instead of paying one pooled open per call. The
  structure shows it: one open for the session, against one open per call on `IDatabase`, so N operations cost
  one open instead of N. **No time is quoted here because none was measured**: the only figure for a single-row
  `Insert` on a database, 1.74 ms with its pooled open included ([benchmark tables](../../benchmarks/README.md#insert-one-row)),
  does not say how much of it the open is.
- Several writes can **succeed or fail together** (`BeginTransaction`), which `IDatabase` cannot offer.
- The session **holds its connection** until it is disposed, so keep it for the span of one piece of work,
  not for the life of a service, and do not leave it waiting on something slow: the pool has a limit.

Proven by `The_operations_of_a_session_return_what_the_server_answered_on_its_one_connection` (four operations,
one connection, still open), `OpenSession_holds_an_open_connection_without_a_transaction_and_closes_it_when_disposed`
and, for the other side, `On_a_database_each_operation_opens_a_connection_and_disposes_it` (four operations on
`IDatabase`, four connections, each disposed).

## Ownership

Whoever opened the connection closes it.

- `OpenSession` and `BeginTransaction`: the session owns the connection and the transaction, and ends them when
  disposed.
- `Use`: the session owns nothing. **Disposing it releases the session only** (it is marked disposed and refuses
  further use); the owner of the connection commits the transaction, rolls it back or closes the connection, when
  and how it chooses.

<!-- compiled: Sessions3 -->
```cs
await using var owner = await database.OpenSession();
var connection = owner.Connection;                                   // or the connection another library opened
await using var transaction = await connection.BeginTransactionAsync();

await using (var session = database.Use(connection, transaction))
{
    var order = new Order { Id = await session.Table<Order>().NewKey<string>(), Total = 10m };
    await session.Table<Order>().Insert(order);
}                                                                    // nothing committed, nothing closed

await transaction.CommitAsync();                                     // the owner commits
```

`Use` does not tie the database to the connection: another holder of the same connection sees no change. The
session carries its own command builder and its own options and logger, so two databases of the same provider,
with different `Entity<T>` configurations, can each `Use` their own connections and each write with its own
table and column names.

`Use` refuses what it cannot run: a `null` connection (`ArgumentNullException`), a connection of a type the
command builder of the database does not support, a transaction that belongs to another connection (all `ArgumentException`), and, **on
SQL Server and MySQL**, a transaction that has already ended, because those providers clear `Transaction.Connection`
and `Use` sees that it is no longer the connection's. **On PostgreSQL** a committed transaction keeps its
`Connection`, so `Use` accepts it, and the end is caught at the first operation with a `DatabaseException`, as in the
[table below](#when-another-library-closes-the-connection-or-ends-the-transaction).

Proven by `A_use_session_never_closes_commits_or_rolls_back_what_it_was_given`, `Disposing_a_use_session_only_marks_it_disposed`,
`Use_leaves_the_connection_open_after_dispose_and_does_not_attach_the_database_to_it` and the three `Use_refuses_...` tests
(`DatabaseSessionTests`; `Use_refuses_a_transaction_that_has_already_ended` uses a double that clears `Connection`, as
SQL Server and MySQL do, so it proves the refusal for those, not for PostgreSQL, which
`A_transaction_committed_behind_a_use_session_gives_a_DatabaseException` covers), and by `Use_runs_in_the_transaction_the_caller_opened_which_the_caller_then_commits`,
`Use_leaves_the_connection_open_after_dispose_and_does_not_attach_the_database_to_it` and
`Two_databases_of_one_provider_used_over_unattached_connections_each_use_their_own_configuration` on the three
servers (`SessionTestsBase`).

## A disposed session

Once a session is disposed, every one of its operations throws `ObjectDisposedException`, and so does every
operation of a `Table<T>()` view made from it, even a view made before the dispose. `Commit`, `Rollback`,
`Table<T>()` and `Sql(...)` throw it too. Disposing twice does nothing.

Proven by `Every_operation_of_a_disposed_session_throws_ObjectDisposedException_naming_the_session`,
`Commit_Rollback_and_Table_of_a_disposed_session_throw_ObjectDisposedException`,
`A_view_made_before_dispose_throws_ObjectDisposedException_when_used_after`, `A_second_dispose_does_nothing`
(`DatabaseSessionTests`) and `Sql_on_a_disposed_session_throws_ObjectDisposedException`
(`SqlInterpolationTests`).

## When another library closes the connection or ends the transaction

A session never reopens a connection and never runs a command outside the transaction it was given. Before each
operation it checks that its connection is open and that its transaction has not ended; if one has, the
operation throws a `DatabaseException` that says which one, and **no command is sent**.

This is what a `Use` session sees when the owner closes the connection or commits, rolls back or disposes the
transaction behind its back. How a provider shows that a transaction has ended differs:

| Provider | After a commit or rollback | After the transaction is disposed |
|---|---|---|
| SQL Server | `Transaction.Connection` is `null`: the session reports it. | `Connection` is `null`. |
| MySQL | `Transaction.Connection` is `null`: the session reports it. | `Connection` is `null`. |
| PostgreSQL | `Transaction.Connection` is **kept**. The session detects the end by reading `IsolationLevel`, which the provider refuses once the transaction is complete; its own `InvalidOperationException` is the inner exception of the `DatabaseException`. | Reading `Connection` throws `ObjectDisposedException`; it is the inner exception. |

Without the check PostgreSQL would still refuse the command ("Transaction is already completed"), it would not run
it outside the transaction; the check makes the failure the same kind on the three providers.

A session from `OpenSession` or `BeginTransaction` can meet the same failure if something closes its connection
through `session.Connection`.

Proven on each provider by `A_connection_closed_behind_a_use_session_gives_a_DatabaseException_and_is_not_reopened`,
`A_transaction_committed_behind_a_use_session_gives_a_DatabaseException` and
`A_transaction_disposed_behind_a_use_session_gives_a_DatabaseException` (`SessionTestsBase`), and without a server by
`A_use_session_over_a_closed_connection_fails_with_a_DatabaseException_and_never_reopens_it`,
`A_session_whose_own_connection_was_closed_behind_its_back_fails_with_a_DatabaseException`,
`A_use_session_whose_transaction_ended_behind_its_back_fails_with_a_DatabaseException`,
`A_transaction_that_keeps_its_connection_once_committed_behind_the_session_back_gives_a_DatabaseException`,
`A_transaction_disposed_behind_the_session_back_that_throws_when_asked_its_connection_gives_a_DatabaseException`
and `Every_command_of_a_transaction_session_carries_its_transaction` (every operation, `BulkInsert` included, carries
the transaction).

## One operation at a time

**A session is not thread-safe.** A connection runs one command at a time, so run one operation, then the next,
and finish enumerating a `QueryStream` (or dispose its enumerator) before the next operation: the reader holds
the connection meanwhile. Do not share a session between tasks that run together, and do not `Task.WhenAll` over
it. Leaving a stream early is cheap and keeps the connection usable
(`A_stream_of_a_session_left_early_releases_its_reader_and_keeps_the_connection`).

This is a rule of the interface, not something the library enforces: no test runs two operations at once, and a
session does not guard against it.

## Handing the connection to another library

`Connection` and `Transaction` are the session's own, so another library that works on a `DbConnection` and an
optional `DbTransaction` can take part in the same transaction:

<!-- compiled: Sessions4 -->
```cs
await using var session = await database.BeginTransaction();
var order = new Order { Id = await session.Table<Order>().NewKey<string>(), Total = 10m };
await session.Table<Order>().Insert(order);

await using var command = session.Connection.CreateCommand();
command.Transaction = session.Transaction;                           // the same transaction
command.CommandText = "UPDATE [Customer] SET [Balance] = [Balance] - 10 WHERE [Id] = 'c-7'";
await command.ExecuteNonQueryAsync();

await session.Commit();                                              // both writes commit together
```

- The session keeps ownership. Do not close the connection or end the transaction yourself, and do not keep
  either after the session is disposed.
- `Transaction` is `null` on a session without one, and after `Commit` or `Rollback`.
- A command you create must carry the transaction (`command.Transaction = session.Transaction`): the library cannot
  do it for a command it did not build.

## `Use`, the other way

`Use` is the opposite direction: another library owns the connection (and the transaction), and cl2j.Database
works inside them. A framework opened it, a unit of work began the transaction, and you want `Table<T>()`, the
raw SQL and `Sql(...)` on that same connection, in that transaction:

<!-- compiled: Sessions5 -->
```cs
public sealed class OrderWriter(IDatabase database)
{
    public async Task Save(DbConnection connection, DbTransaction transaction, Order order)
    {
        await using var session = database.Use(connection, transaction);   // releases the session only
        await session.Table<Order>().Insert(order);
    }                                                                      // the caller commits
}
```

Pass a connection that is open, and a transaction begun on it (or `null`). The database whose `Use` you call
supplies the command builder, options and logger.

A bulk insert of a session, `Use` included, waits with the `BulkInsertTimeout` of the database of the session,
whatever opened the connection. While it writes, `Commit` and `Rollback` of a session on that connection are
refused: see [Bulk insert](bulk-insert.md#using-the-connection-while-it-is-written).

## Implementing the interfaces yourself

`BaseDatabase` implements `IDatabase`, and every provider database derives from it. A class that implements
`IDatabase` or `IDatabaseSession` itself (a decorator, a fake) implements all their members: see
[Testing and fakes](migrating-to-7.md#8-testing-and-fakes).

## Logging

A session logs at the levels of its database. A failure of one of its operations is logged at
`DatabaseOptions.ExceptionLevel` and rethrown, a cancellation you asked for is not logged, and the trace of a raw
query is written as the database writes it. A `Use` session logs through the database whose `Use` was called,
not through the one that may be attached to the connection.

Proven by `A_failure_of_a_session_operation_is_logged_at_the_exception_level_and_rethrown`,
`A_raw_query_of_a_session_is_traced_as_the_database_traces_it`, `A_cancelled_session_operation_is_not_logged_as_a_failure`
and `The_trace_and_the_failures_of_a_use_session_go_to_the_logger_and_levels_of_its_database`.

## Limits

- No nested transactions or savepoints; use the `DbTransaction` of `session.Transaction` directly.
- No library support for an ambient `TransactionScope` on a session, which has its own transaction. The calls made on `IDatabase` inside a scope do run in it: see [Transactions](transactions.md#limits).
- A session's raw SQL, `Sql(...)` and table views take no `DbTransaction` argument: the session's own is used.

See also [Queries](queries.md#on-a-session) and [Interpolated SQL](queries.md#interpolated-sql-sql),
[Transactions](transactions.md).
