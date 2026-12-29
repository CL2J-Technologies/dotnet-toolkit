# cl2j.Database.MySql

The MySQL provider for `cl2j.Database`, on MySqlConnector 3.0. It is a `RelationalCommandBuilder`
subclass (see [implementing-a-provider.md](implementing-a-provider.md)), so every statement, the
parameter binding and the reader are the ones SQL Server uses; this page covers what is MySQL's own.

**Requires MySQL 8.0.13 or later.** A Guid key is declared `DEFAULT (UUID())`, and an expression
default arrived in 8.0.13. The tests run against `mysql:8.4`.

## Registering

<!-- compiled: ProvidersMysql1 -->
```csharp
services.AddMySqlDatabase(o => o.ConnectionString = connectionString);   // "Server=...;Database=app;User ID=...;Password=..."
```

Then `IDatabase` comes from the container, and `database.Table<Customer>().CreateTable()` makes a table.

`AddMySqlDatabase(configure)` mirrors `AddSqlServerDatabase`: it registers the
command builder, the `DatabaseOptions` and `IDatabase` (a `MySqlDatabase`, which opens a `MySqlConnection` for each call or session),
validates the options when the host starts, and has a named overload for several configurations, and one that takes the
factory of a [derived command builder](implementing-a-provider.md#registering-it). See
[Getting started](../getting-started.md#3-wire-it-up).

Options that come from the configuration of the application are set with the `IServiceProvider`: the lambda takes it
first. It runs once, when the options of that database are first needed (at host start, where they are validated, else
when the database is first resolved), so a value bound after the registration is read. A named overload takes it the same way, and so does the one that
registers a derived command builder.

<!-- compiled: ProvidersMysql3 -->
```csharp
services.AddMySqlDatabase((provider, o) => o.ConnectionString = provider.GetRequiredService<IConfiguration>().GetConnectionString("Orders"));
```

A type with no schema lives in the database of the connection (`DATABASE()`): MySQL calls a database
what SQL Server calls a schema. Names are quoted with backticks.

## Type mapping

| CLR type | MySQL column | Notes |
|---|---|---|
| enum | `int` | |
| `bool` | `tinyint(1)` | |
| `byte` | `tinyint unsigned` | a signed `tinyint` reads back as `sbyte` |
| `short` / `int` / `long` | `smallint` / `int` / `bigint` | |
| `float` | `double` | see below |
| `double` | `double` | |
| `decimal` | `decimal(p,s)` | precision required, as on SQL Server |
| `Guid` | `char(36)` | the form MySqlConnector reads back as a `Guid` |
| `char` | `char(1)` | |
| `string` | `varchar(n)`, or `longtext` with no length | no `varchar(max)` in MySQL |
| `byte[]` | `varbinary(n)`, or `longblob` with no length | |
| `DateTime` | `datetime(6)` | |
| `DateTimeOffset` | `datetime(6)` holding UTC | the offset is not kept |
| `DateOnly` | `date` | |
| `TimeOnly` / `TimeSpan` | `time(6)` | |
| JSON property | `json`, or `varchar(n)` with a length | |
| `int` / `long` key | `... AUTO_INCREMENT PRIMARY KEY` | key read with `SELECT LAST_INSERT_ID()` |
| `Guid` key | `char(36) DEFAULT (UUID()) PRIMARY KEY` | |

`float` is stored in a `double` column on purpose. MySQL's `FLOAT` travels as text with six
significant digits (16777216 reads back as 16777200) and refuses `float.MaxValue` as out of range;
a `double` holds every `float` exactly. The generated reader converts the value back to `float`.
Covered by `TypeMatrixTests` and `TypeEdgeValueTests` (the `float` cases).

## Guid and `GuidFormat`

The provider declares a `Guid` column `char(36)`, which goes with MySqlConnector's default
`GuidFormat`: leave the setting alone and every write path stores the usual text, and reads it back.

To store 16 bytes instead, set `GuidFormat=Binary16` in the connection string **and** declare the
column yourself:

<!-- compiled: ProvidersMysql2 -->
```csharp
[Table("BinaryKeyed")]
public class BinaryKeyed
{
    [Column(Name = "Id", TypeName = "binary(16)", IsKey = true, KeySource = KeySource.Caller)]
    public Guid Id { get; set; }
}
```

- Use `binary(16)`. The bytes are stored in the order the Guid is written.
- The key comes from the application: the server default, `DEFAULT (UUID())`, is text.
- Do not combine `Binary16` with a `char(36)` column: `Insert` and the batched insert fail (or, for
  bytes that happen to be valid text, store 16 characters), and the bulk copy stores 32 hexadecimal
  digits without hyphens.
- A `varbinary(16)` column is read too: `GetValue` hands back its bytes, and the library then reads it
  through `GetGuid`. In your own code, call `GetGuid`.

Pinned by `GuidFormatTests`.

## Bulk insert

`BulkInsert` has two strategies, chosen by the connection string, and both are all-or-nothing:

| Connection string | Strategy | Needs |
|---|---|---|
| contains `AllowLoadLocalInfile=true`, and not `NoBackslashEscapes=true` | `MySqlBulkCopy` (`LOAD DATA LOCAL INFILE`) | the server must allow it too: `local_infile=ON`, off by default since 8.0 |
| otherwise (including `NoBackslashEscapes=true`) | multi-row `INSERT` statements of 1000 rows (a [derived provider](implementing-a-provider.md#what-to-watch-for) can change the size) | nothing |

Neither is atomic by itself: `LOAD DATA LOCAL` implies `IGNORE`, so a duplicate key is skipped and
the other rows are kept, and each `INSERT` statement commits on its own. When the caller passes no
transaction the provider opens one and rolls it back on failure, so a failed bulk insert stores
nothing, as `SqlBulkCopy` does. With a caller's transaction the rollback is the caller's.
The provider also throws a `DatabaseException` when `MySqlBulkCopy` reports a warning (a value
too long, NaN, an out-of-range number): the server would otherwise store a changed value and say
nothing. Covered by `MySqlBehaviourTests` (duplicate keys, empty input, value too long) and by
the shared bases, which run twice (`...BulkCopyTests` use the `AllowLoadLocalInfile` string).

Empty input writes nothing. Without `AllowLoadLocalInfile` the fallback is slower but needs no
server setting.

**`NO_BACKSLASH_ESCAPES`.** A server in that `sql_mode` needs `NoBackslashEscapes=true` in the connection
string, for the driver to quote its values to match. `MySqlBulkCopy` cannot work there: it writes its escape
character into the `LOAD DATA` statement as the literal `'\\'`, which that mode reads as two characters, and
the server answers `Field separator argument is not what is expected`; MySqlConnector 3 has no setting for it. So
with `NoBackslashEscapes=true` the provider uses the `INSERT` statements, even with `AllowLoadLocalInfile=true`.
The option is read from the connection string, not from the session, so there is no extra round trip. Pinned by
`NoBackslashEscapesTests`, with backslashes, quotes, tabs and line breaks, on both strategies.

## Differences from SQL Server

Each line is pinned by a test in `MySqlBehaviourTests`, run against MySQL 8.4.

- **Offsets.** A `DateTimeOffset` is converted to UTC on all three write paths (parameter, batched
  insert, bulk copy); `08:00 -05:00` is stored as `13:00`, and read back with offset zero.
  `An_update_converts_the_offset_the_same_way`, `A_DateTimeOffset_is_stored_as_the_utc_instant...`.
- **Precision.** Six fractional digits; the seventh is truncated, never rounded (`.9999999` becomes
  `.999999`, it does not carry). `The_seventh_fractional_digit_is_truncated_not_rounded`.
- **`DateTimeKind` is ignored.** A `Local` value is written as the wall clock it carries, not moved to
  UTC, and reads back `Unspecified`. `The_kind_of_a_DateTime_is_ignored_not_converted`.
- **Range.** MySQL documents 1000-01-01 as the first supported `datetime`/`date`, but on 8.4 year 1
  and 9999-12-31 round-trip through all three paths, so the provider does not clamp. Stay at year
  1000 or later to be safe across servers. `Dates_below_the_documented_year_1000_minimum...`.
- **Collation.** The default `utf8mb4_0900_ai_ci` is accent- and case-insensitive: the keys
  `Renée` and `RENEE` collide (error 1062), and a lookup by key or by example finds a row whatever
  the case or accent. `String_keys_that_differ_only_by_accent_or_case_collide`.
- **Row size.** A row is limited to 65,535 bytes, and `varchar(n)` counts `n * 4` in utf8mb4: two
  `varchar(10000)` columns fail at `CreateTable` with error 1118, a single `varchar(20000)` with
  1074 (the limit is 16,383 characters). A string with no length is `longtext`, stored out of line,
  and has no such limit. `Two_varchar_columns_over_the_65535_byte_row_limit...`.
- **Value too long.** Under the default strict mode `Insert` and the batched insert throw
  `MySqlException` (1406, nothing stored). The bulk copy would truncate; the provider refuses it
  with a `DatabaseException`, so the three paths agree.
- **Duplicate key in a bulk insert.** Nothing is stored without a caller transaction. With one,
  the batched strategy keeps the statements before the failing one (2000 of 2500 rows in the test)
  and the bulk copy keeps every row but the duplicate (2499), until the caller rolls back.
- **`float`** is a `double` column (above); **`TimeSpan`** is a `time(6)` and holds up to
  +-838:59:59, so a span over a day is stored, not refused.

## Upsert and InsertIfNotExists

MySQL's `ON DUPLICATE KEY UPDATE` updates the row of whatever unique index conflicts, and gives no way to
choose one. A new key with the email of another row would overwrite that other row. So:

- Only the primary key can be matched. Another `match` throws `NotSupportedException`.
- A table whose key the server supplies (`AUTO_INCREMENT`, `UUID()`) has neither operation.
- An `Upsert` that would write another row fails as a whole, and the library reports a `DatabaseException`:
  another unique index of the table already holds a value of the row. Its inner exception is the server's
  error 1242, which the statement raises on purpose, or 1062 when the row found by its key takes the value
  of another.
- `InsertIfNotExists` on a table with a second unique index throws that same exception when the value is
  held by a row of another key.
- A call on the database that the server ends with a deadlock (1213) is run again. On a session or in a
  transaction, the error reaches you.

## Upgrading to 7.1 (MySqlConnector 3.1)

cl2j.Database.MySql 7.1 depends on MySqlConnector 3.1.0, up from 3.0.0, which has security advisories. An
application that referenced 3.1.0 itself to get the fix can drop that reference. What your application can notice:

- With `SslMode=VerifyCA` or `VerifyFull`, an untrusted server certificate now fails the handshake. The
  zero-configuration TLS of MariaDB needs `DeferCertificateValidation=True`.
- With `SslMode=VerifyFull` and `SslCa`, a revoked certificate is rejected.
- GSSAPI authentication is used only if `ServerSPN` is set or no password is given.
- A command on a connection whose ambient transaction has completed now throws instead of running outside any
  transaction.
- `CertificatePassword` is removed from `ConnectionString` once the connection is open.

## Upgrading to 7.0 (MySqlConnector 3.0)

cl2j.Database.MySql 7.0 depends on MySqlConnector 3.0, up from 2.6. No connection string default
changed. What your application can notice:

| Change | To keep the old behaviour |
|---|---|
| Under `GuidFormat=Binary16`, a `varbinary(16)` column is no longer a `Guid` to `GetValue`: your own code that expected one gets bytes. A 16-byte `byte[]` property on such a column can now be read. `Guid` properties and keys read as before. | Call `GetGuid`. |
| Traces follow the stable database conventions only: `db.system`, `db.statement`, `db.name`, `db.user`, `db.connection_string`, the `net.*` tags and the `exception` event are gone, and `OTEL_SEMCONV_STABILITY_OPT_IN` is ignored. `WithSemanticConventionsKinds` is obsolete and does nothing. | Update dashboards and alerts to the new names (`db.system.name`, `db.query.text`, `db.namespace`, ...). |
| A `TransactionScope` with `IsolationLevel.Unspecified` runs `SERIALIZABLE` instead of the server default. | Name the level in `TransactionOptions`, for example `IsolationLevel.RepeatableRead`. |
| With `ConnectionReset=False`, a pooled connection whose database was changed keeps its session state (variables, temporary tables) when it is reused. | Leave `ConnectionReset` at its default, `True`. |
| `GetSchema("Tables")` returns several columns as `ulong` instead of `long`. | Convert with `Convert.ToInt64`. |
| With `UseCompression=True` on .NET 11, `zstd` is preferred over `zlib` when the server supports it. | Set `UseCompression=False` if `zstd` is a problem. |

Also new: a transaction reports `SupportsSavepoints`, an `InvalidCastException` from a typed getter
names its column, and a binary `Guid` parameter is written correctly under
`NO_BACKSLASH_ESCAPES`. `GuidFormatTests` and `DriverBehaviourTests` pin these on `mysql:8.4`, all
but the compression one.
