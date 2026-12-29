# Edge cases

Behaviour that surprises people, in one place. Each entry says whether a repository test proves it or
whether it was observed against SQL Server 2022 while writing these docs (**observed**: no test yet).

## Reading

- **Columns are matched by name, not by position.** Extra columns are ignored; a missing one throws an error
  that names it. (`ReaderTests`, `DbReaderExtensionsTests`.)
- **The column type must be the property type.** `tinyint` into `int` throws `InvalidCastException`; narrower
  integers do not widen. `datetime`, `smalldatetime`, `datetime2`, `money` and `numeric` read fine.
  (`TypeKeyAndForeignTableTests`.) See [Type mapping](type-mapping.md#reading-tables-the-library-did-not-create).
- **A `NULL` in a `Required` column throws** (`SqlNullValueException`); in an optional `int` it reads as `0`.
  Use `int?` to keep the `NULL`. (**Observed.**)
- **A get-only property that is not `[Ignore]`d** makes the first read throw a `DatabaseException` naming the type and
  the property (before 6.6.0: a Roslyn `CS0200`); `Insert` still writes it. (`GetOnlyPropertyTests`.)
- **Nested and `internal` classes read** (before 6.7.0, a non-public one was refused).
  (`TypeKeyAndForeignTableTests`, `DbReaderExtensionsTests`.)
- **The generated reader and the run-time one read the same values or throw the same exception**, for every
  mapped type and every driver shape. (`RowReaderParityTests`, `ReaderParityTests` on each provider.) See
  [How rows are read](row-reader.md).

## Querying

- **`new { Name = (string?)null }` matches nothing**, because it becomes `[Name] = NULL`. A `null` example
  object returns every row. (**Observed**; the second half is tested.)
- **No `LIKE`, `OR`, range or `IN` by example.** Use SQL.
- **`QueryKeys` batches at 2000 keys**, and an empty list sends nothing. (`QueryKeyBatchesTests`,
  `BulkAndBatchTests`.)
- **Raw SQL has no column to bind from.** A `string` is `nvarchar` even against a `varchar` key. Cast in the SQL:
  `WHERE Id = CAST(@id AS varchar(36))`, or send an `AnsiString`. Filters of a table view are bound from their
  column. See [Parameters and the plan cache](parameters-and-plan-cache.md#filters-raw-sql-and-varchar-columns).
- **On SQL Server, a value outside ASCII is compared as `nvarchar`**, with a `varchar` key or column too: the column
  is converted and its index can be scanned. (`KeyCharacterTestsBase`,
  `A_key_lookup_outside_ascii_converts_the_column_and_scans`.)

## Writing

- **A generated key is overwritten**, even when you set it. A caller-supplied `Guid` for a key column the server
  supplies is ignored too. (`GeneratedKeyTests`, `TypeKeyAndForeignTableTests`; the string case is **observed**.)
- <a id="default-is-ddl-only"></a>**`Default` is DDL only.** The generated `INSERT` lists every non-generated
  column, so a `null` property is written as `NULL` and the column default is never used. A raw
  `INSERT` that omits the column gets the default. (**Observed**; the DDL text is tested.)
- **A `DateTimeOffset` is stamped with "now" only by `UpdateColumn(..., null)` on a non-nullable
  `DateTimeOffset` property.** A `DateTimeOffset?` set to `null` stays `NULL` on `Insert` and `BulkInsert`.
  (`UpdateColumn_with_no_value_for_a_timestamp_stamps_the_current_time`, `Insert_round_trips_null`,
  `BulkInsert_round_trips_null`.)
- **`Update` rewrites every non-key column**: a stale copy overwrites a newer row. There is no concurrency
  token.
- **`BulkInsert` enumerates a lazy `IEnumerable` once**, so it keeps the generated keys (fixed in 6.6.0; before, the
  second pass failed with `Column 'Id' does not allow DBNull.Value`). See [Bulk insert](bulk-insert.md#lazy-sequences). (`DefectFixTests`.)
- **`BulkInsert` takes its timeout from the database or the session it runs on.** See
  [Bulk insert](bulk-insert.md#timeout). (`BulkWriteTests`; `BulkInsertTimeoutTests` for the arithmetic.)
- **The source of a `BulkInsert` is read during the write**, and must not use the connection being written: a
  library operation is refused; on SQL Server the driver refuses a raw command when the copy has a transaction
  the command does not carry, and the command hangs when the driver accepts it (your transaction on the command,
  `TransactionScope`, `EnlistTransaction`; observed, no test pins the hang). See
  [Bulk insert](bulk-insert.md#using-the-connection-while-it-is-written).

## Text and JSON

- **`string` and `char` are `varchar`**: characters outside the collation become `?` silently
  (`TypeEdgeValueTests`). JSON columns are `nvarchar(max)` since 6.6.0 and keep non-Latin text; a table
  created before then keeps `varchar` until you migrate the column. See [JSON columns](json-columns.md#unicode).
  (`DefectFixTests`.)
- **On SQL Server, a `varchar` key or `match` column does not find a value it could not hold**: declare it
  `nvarchar` when its values come from people. See
  [Type mapping](type-mapping.md#strings-are-varchar-not-nvarchar). (`SqlServerUpsertUnicodeTests`.)
- **JSON writes every property**, including `0`/`false`/`null`, so a non-default initializer no longer wins on read
  (fixed in 6.6.0; rows written earlier are unchanged). See [JSON columns](json-columns.md#write-options).
- **A JSON `null`** is the text `null` on `Insert` and SQL `NULL` on `BulkInsert`; both read back as `null`.
  (`KeyAndJsonFixTests`.)

## Schema

- **A composite key is one table-level `PRIMARY KEY`** and you supply every key column (none is an identity or
  a default). `QueryKey`/`DeleteKey` still need one key. See [Keys](keys.md#composite-keys). (`DefectFixTests`.)
- **A string key needs a `Length`**: `CreateTable` throws a `DatabaseException` that names the property, on every
  provider (6.6.0; before, the server refused the `varchar(max)` key). A `TypeName` also satisfies it. (`KeyDeclarationTests`.)
- **A missing database schema is not created.** (**Observed.**)
- **An entity with no key** can be created and inserted into, but `Update` and `Delete` fail and `QueryKey`
  throws. (**Observed.**)
- **Nothing migrates.** A changed class never alters its table.

## Process-wide state

- Nothing about a database is process-wide: each database has its own command builder, options and logger, and
  the sessions it opens carry them (`OperationContextTests`, `DatabaseRegistrationTests`).
- Entity descriptions are cached per type and formatter (`DescriptorCacheTests`).

## Known defects (open)

None listed. [#42](https://github.com/CL2J-Technologies/dotnet-toolkit/issues/42), Roslyn as a run-time
dependency of the first read, ends with 6.7.0: see [How rows are read](row-reader.md).
