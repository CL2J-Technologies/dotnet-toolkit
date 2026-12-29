# Upsert and InsertIfNotExists on the table view (#238)

Target: cl2j.Database 7.1.0. Size: a project.

## Intent

Eleven statements written by hand in two applications that use the library were read. They are what this must replace:

| Need | Count |
| --- | ---: |
| Insert a row unless it exists | 6 |
| Insert or replace a row by its key | 3 |
| Insert or update by a unique column that is not the key, keeping one column as first inserted | 1 |
| Increment a counter | 1 |

Four of them have no lock and no retry, so two calls at the same time can fail on a duplicate key. The library should make the safe form the short one.

## Goals

- Two operations on `Table<T>()`, for one row: `Upsert` and `InsertIfNotExists`.
- Two calls at the same time on the same new row both succeed, on the three providers.
- The row matched is the one the caller asked for, or the call fails. Nothing is ever written to another row.
- Every rule of this document has a test.
- An application or a fake compiled against 7.0 compiles and runs unchanged.

## Non-goals

- Several rows at once. None of the statements read needs it.
- A condition on the update, or an expression such as `Count + 1`: that stays raw SQL.
- Saying whether `Upsert` inserted or updated. The three servers do not report it alike.
- Creating an index. The library never does it here.

## Approaches

| Approach | Trade-off |
| --- | --- |
| **A. Two methods, matching on the key or on another unique index** (chosen) | Covers ten of the eleven statements, all on SQL Server. MySQL cannot choose the index, so it takes the key only. |
| B. The primary key only | Smaller and the same everywhere, but two of the eleven stay raw SQL. |
| C. A builder with conditions and expressions | Much more to write and test, for one of the eleven. |

## The API

```csharp
await db.Table<PaymentMethod>().Upsert(item);

// By a unique column, leaving CreatedOn as it was first written
await db.Table<Device>().Upsert(item, match: x => x.DeviceId, insertOnly: x => x.CreatedOn);

bool added = await db.Table<Wallet>().InsertIfNotExists(wallet);
bool added = await db.Table<Signup>().InsertIfNotExists(signup, match: x => x.Email);
```

- `match` and `insertOnly` take a property, or several: `x => new { x.CallId, x.UserId }`. Anything else, or a property that is not a column, throws `ArgumentException`.
- Without `match`, the primary key is used, composite keys included.
- Each has the usual `CancellationToken`. `Upsert(item, cancellationToken)` compiles, as `Insert` does.
- `Upsert` returns nothing. `InsertIfNotExists` returns whether the row was added.
- Both work on a database, on a session and on a table named at run time.
- They are members of `IDatabaseTable<T>` with a default implementation that throws `NotSupportedException`, as the session members of `IDatabase` do.

## Behaviour

**Columns.** An update writes every column except the primary key, the `match` columns and the `insertOnly` columns. When none is left, `Upsert` leaves an existing row as it is.

**A key the server supplies** (identity, server Guid). Matching on it throws `NotSupportedException`, with a message that names `Insert` and `Update`. Matching on another column works, except on MySQL: there, a table whose key the server supplies has neither operation.

**A key from a generator.** Used without `match`, a new key is generated only if the property holds its default value; otherwise the value of the item is the one matched. With `match`, a key is generated for the insert.

**The key after the call.** When `match` is not the key, the row that exists has its own key, not the one just generated. `Upsert` reads the stored key back into the item, a server Guid included. When `InsertIfNotExists` returns `true`, the item gets what `Insert` gives it (generated keys and the identity). When it returns `false`, the item keeps the key it had before the call.

**Null.** A null value in a `match` column throws `ArgumentException`: SQL never matches it, so each call would add a row.

**No key and no `match`** throws `InvalidOperationException`.

**Another unique index violated.** The error of the server reaches the caller, as with `Insert`. On MySQL it is a `DatabaseException`, see below.

## The SQL

The core of the statements below was run on SQL Server 2022, PostgreSQL 17, MySQL 8.4 and MariaDB 10.11, and by eight connections writing the same 3,000 keys on all but MariaDB. What was not run says so.

### SQL Server

```sql
DECLARE @own bit = CASE WHEN @@TRANCOUNT = 0 THEN 1 ELSE 0 END;
IF @own = 1 BEGIN SET XACT_ABORT ON; BEGIN TRANSACTION; END;
UPDATE t WITH (UPDLOCK, SERIALIZABLE) SET ... WHERE <match>;
IF @@ROWCOUNT = 0 INSERT INTO t (...) VALUES (...);
IF @own = 1 COMMIT;
```

```sql
INSERT INTO t (...) SELECT ... WHERE NOT EXISTS (SELECT 1 FROM t WITH (UPDLOCK, SERIALIZABLE) WHERE <match>);
```

- `UPDATE` then `INSERT`, not `MERGE`: the same guarantee, without the defects known of `MERGE`.
- The transaction and `XACT_ABORT` are only for a call that is in no transaction. In the caller's, a duplicate key must not doom it. Checked: the transaction stays usable, and the option does not outlive the call.
- Eight connections: no error with these two statements. Without the locks, `UPDATE` then `INSERT` gave one duplicate key, and `INSERT ... WHERE NOT EXISTS` more than 2,300 on each connection.
- A deadlock with other statements stays possible. It reaches the caller, and the documentation says so.
- `match` must be a unique index. When it is not the primary key, `Upsert` first counts the matching rows, two at most, under the same locks, and throws before it writes if there are two (not run).
- **A `match` column that is not a key needs two parameters** (not run). The search uses one typed as filters are (`varchar` for a declared `varchar` column), or it scans and locks the whole index. The value stored stays `nvarchar`, or text can be lost (#241). The `WHERE` compares with both: a character the code page does not have becomes `?` in the first, and the second then keeps the row of another value from matching.

### PostgreSQL

`INSERT ... ON CONFLICT (<match>) DO UPDATE SET c = EXCLUDED.c`, and `DO NOTHING` for `InsertIfNotExists`, whose affected rows give the answer. `RETURNING` reads the key back. The server itself refuses a `match` with no unique index.

When the table has a second unique index, two calls inserting the same new row can still fail on that one: 3 errors in 24,000 calls in the trial. Nothing was written by the call that failed, so outside a transaction the library runs it once more, and the row is then found. In the caller's transaction the error has already ended it, so it reaches the caller. The documentation says so.

### MySQL

MySQL updates the row of any unique index that matches, and gives no way to choose. In the trial, inserting a new key with the email of another row overwrote that other row. With the statements below, eight connections gave no error, and exactly one `true` per key.

- A `match` other than the primary key throws `NotSupportedException`. It is never ignored.
- Each assignment checks the key, and fails the statement when the row is another one:

```sql
INSERT INTO t (...) VALUES (...)
ON DUPLICATE KEY UPDATE c = IF(t.k = @k, @c, (SELECT 1 UNION ALL SELECT 2)), ...
```

- That failure is error 1242. The library turns it into a `DatabaseException` that says another unique index of the table already holds a value of the row.
- `InsertIfNotExists` cannot use the affected rows: with the driver's default they are 1 in both cases. It uses `LAST_INSERT_ID(1)` in the update, reset by `DO LAST_INSERT_ID(0)` before, and reads it after.
- The statements use the parameters, not `VALUES()` (deprecated) nor a row alias (absent from MariaDB).

## Command builders

- `RelationalCommandBuilder` gets one virtual method per statement; its own implementation throws `NotSupportedException`. The three providers override them.
- `ICommandBuilder` gets the same with default implementations, so that a builder written for 7.0 compiles.
- Statements are kept as the others are, per set of `match` and `insertOnly` columns.

## Tests and documentation

Test first, every added line covered. **Every rule above has at least one test, and the pull request lists them, rule by rule.** A rule that cannot be tested is listed there with the reason.

Against a real server, on each provider:

| Rule | Test |
| --- | --- |
| Insert, then update | A new row, then the same key with other values; `InsertIfNotExists` gives `true`, then `false` and changes nothing |
| Match | Key, composite key, one unique column, two columns; refused on MySQL other than the key |
| `insertOnly` | Kept on update, written on insert; nothing left to update |
| Keys | Caller, generator (empty and set), identity and server Guid refused as the match, stored key read back, key kept on `false` |
| Refusals | Null match value, no key, an expression that is not a property, a property that is not a column |
| Another unique index | The error reaches the caller, and the other row is unchanged |
| Values | JSON, type handlers, null, enum, `varchar` with characters outside its code page |
| Transactions | None, a session, a session with a transaction: commit, rollback, and still usable after a duplicate key |
| Table named at run time | Both operations |
| Same time | Eight connections on the same new keys, with and without a second unique index |
| Cancellation | No transaction left open on the connection |

SQL Server only: the plan of a `match` on a `varchar` column seeks; two rows matching throws and writes nothing; a trigger on the table; `XACT_ABORT` does not outlive the call.

Without a server: the text of each statement, the statements kept once per set of columns, the default implementations of the interfaces, a fake and a builder written for 7.0. The same-time tests must fail when the locks are removed; that run is reported in the pull request.

- `docs/insert-update-delete.md` gets a section, with the MySQL limit and deadlocks; `docs/extending.md` gets the builder methods.

## Left to the builder

Overload shapes, method names in the builders, how the property lists are read and cached, and the texts of the messages.
