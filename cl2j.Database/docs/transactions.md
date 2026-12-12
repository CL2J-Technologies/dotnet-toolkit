# Transactions

Transactions live on the connection. `IDatabase` opens a connection per call, so it cannot take part in
one.

> **Since 7.0, a [session](sessions.md) does this for you:** `await using var session = await database.BeginTransaction();`
> carries the transaction on every operation, commits with `session.Commit()` and rolls back when it is disposed
> without a commit. `database.Use(connection, transaction)` runs the same operations inside a transaction another
> library began. This page covers the `DbConnection` way.

```cs
await using var connection = await database.CreateConnection();

await using (var transaction = await connection.BeginTransactionAsync())
{
    var id = await connection.NewKey<Order>();           // SelfGeneratedKey entity

    await connection.Insert(new Order { Id = id, Total = 10m }, CancellationToken.None, transaction);
    await connection.Update(existing, CancellationToken.None, transaction);
    await connection.DeleteKey<Order>(oldId, CancellationToken.None, transaction);

    await transaction.CommitAsync();
}   // disposed without a commit: rolled back
```

- `BeginTransactionAsync` is the standard `DbConnection` method; the library does not wrap it.
- The write methods (`Insert`, `Update`, `UpdateColumn`, `Delete`, `DeleteKey`, `Execute`, `BulkInsert`),
  the queries and the DDL methods all have an overload ending in `CancellationToken, DbTransaction? transaction`.
  You pass the transaction **explicitly** on every call that should take part.
- A call that does not receive the transaction is not part of it. Forgetting the argument is not
  caught by the library.
- A rollback undoes every statement that was given the transaction (`A_rollback_undoes_every_statement_of_the_transaction`).
- A [table view](extending.md#another-table) is the exception to passing it on every call: it is made with the
  transaction, `connection.Table<Order>(transaction)`, every operation on it runs in it, and none takes another.
  Make a view for each transaction. `Table<Order>()` without a transaction is a view outside of any.

## What is covered by tests

Commit and rollback of `Insert`, `Update` and `DeleteKey`, always with `CancellationToken.None`
(`TransactionTests`). A failed or cancelled `BulkInsert` leaves nothing after the rollback
(`BulkInsertStreamingTestsBase`, see [Bulk insert](bulk-insert.md#failures-and-cancellation)). The overloads for
`UpdateColumn`, `Execute` and the queries accept a transaction too but have **no test** of their own.

Every operation of a table view is covered committed and rolled back on the three servers
(`TableViewTestsBase`), its table statements on SQL Server and PostgreSQL: MySQL commits DDL on its own.

## Limits

- No ambient `TransactionScope` support is documented or tested.
- No nested transactions or savepoints in the API; use `DbTransaction`/`SqlTransaction` directly.
- `IDatabase` methods take neither a transaction nor a cancellation token.
