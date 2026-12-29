# Transactions

A transaction lives on a connection, and a [session](sessions.md) is a connection held for several
operations. `database.BeginTransaction()` returns a session that carries a transaction: every operation of the
session, and of every `Table<T>()` view made from it, runs in that transaction without being passed it.

The examples use this table:

<!-- compiled: Transactions0 -->
```cs
[Table("Order")]
public sealed class Order
{
    [Column(Name = "Id", IsKey = true)]
    public int Id { get; set; }

    [Column(Name = "Total", Length = 18, Decimals = 2)]
    public decimal Total { get; set; }
}
```

<!-- compiled: Transactions1 -->
```cs
await database.Table<Order>().CreateTableIfRequired();

await using (var session = await database.BeginTransaction())
{
    var orders = session.Table<Order>();
    var order = new Order { Total = 10m };

    await orders.Insert(order);
    order.Total = 12m;
    await orders.Update(order);
    await orders.Delete(order);

    await session.Commit();
}   // disposed without a commit: rolled back
```

- `BeginTransaction(isolationLevel)` takes the level to begin at; the default is the level of the driver.
- A rollback undoes every statement of the session (`An_explicit_rollback_discards_every_statement_of_the_transaction`).
- `Commit()` and `Rollback()` end the transaction. After either, the session has none and refuses further
  operations: open another session.
- A call on `database` itself, not on the session, is not part of the transaction: it opens its own connection.
  Make every call of the unit of work on the session.
- Raw SQL, `Sql(...)`, `QueryStream`, `BulkInsert` and the schema operations of a session run in its transaction
  too.

## A transaction another library began

`database.Use(connection, transaction)` runs the same operations inside a connection and a transaction that
something else owns, and leaves the commit to its owner. See [Ownership](sessions.md#ownership).

## What is covered by tests

Commit, rollback and the isolation level are run against SQL Server, MySQL and PostgreSQL by `SessionTestsBase`.
Every operation of a table view is covered committed and rolled back on the three servers
(`TableViewTestsBase`), its table statements on SQL Server and PostgreSQL: MySQL commits DDL on its own. A failed or
cancelled `BulkInsert` leaves nothing after the rollback (`BulkInsertStreamingTestsBase`, see
[Bulk insert](bulk-insert.md#failures-and-cancellation)).

## Limits

- An ambient `TransactionScope` is not something the library manages, and it is not for a session, which has its transaction. The calls made on `IDatabase` inside a scope (`Table<T>()` and raw SQL) run in the scope's transaction, as the driver enlists each connection, and are rolled back when it is not completed: run against the three servers by `AmbientTransactionTestsBase`. A `BulkInsert` inside one is not covered: see [Bulk insert](bulk-insert.md#failures-and-cancellation).
- No nested transactions or savepoints in the API; use `session.Transaction` directly.
- A database's own raw SQL methods take neither a transaction nor a cancellation token.
- `Upsert` and `InsertIfNotExists` are not run again in a transaction, the session's or an ambient one: a deadlock, or on PostgreSQL a duplicate on a second unique index, reaches you and the transaction is run again as a whole. Neither is a call on a session without a transaction, on SQL Server and MySQL. See [Upsert and InsertIfNotExists](insert-update-delete.md#upsert-and-insertifnotexists).
