# Errors and diagnostics

## Exceptions

Database errors reach you as they come from the driver (`SqlException`). The library adds its own
`DatabaseException` (`cl2j.Database.Exceptions`) for misuse:

| Situation | Exception |
|---|---|
| A connection given to `database.Use(...)` that the command builder of the database does not support | `ArgumentException` naming the connection type |
| A type with no column mapping | `No column type for 'X' on 'Y'. Declare one with [Column(TypeName = "...")], or register a handler for the type with AddTypeHandler.` |
| A second [type handler](type-handlers.md) for the same type on one database | `InvalidOperationException: The default database already has a type handler for 'X'.` |
| A type handler on, or stored as, a `Nullable<>` | `ArgumentException: A type handler cannot be declared on a Nullable<>: ...`; see [Type handlers](type-handlers.md#which-types) |
| `CreateTable` with a handler whose stored type has no column type | `No column type for 'X' on 'Y'. Declare one with [Column(TypeName = "...")], or return one from GetColumnType on its type handler.` |
| Type handlers on a command builder that does not derive from `RelationalCommandBuilder` | `Type handlers are registered on the default database, but its command builder 'X' does not derive from RelationalCommandBuilder.` |
| A [type mapper](extending.md#extend-the-type-mapping) on a command builder that does not derive from `RelationalCommandBuilder` | `A type mapper is registered on the default database, but its command builder 'X' does not derive from RelationalCommandBuilder.` |
| A `UseTypeMapper` factory that returns null | `A type mapper factory registered on the default database returned null.` |
| A provider whose `CreateTypeMapper` returns null | `'XCommandBuilder.CreateTypeMapper' returned null.` |
| A type mapper giving a property the handler of another type | `The type mapper gave Order.Paid, a 'Boolean', the handler 'EmailHandler' of 'Email'.` |
| A type mapper giving a handler that stores a `Nullable<>` | `The type mapper gave Order.Paid the handler 'XHandler', which stores a Nullable<>. A nullable property is served by a handler of the types it wraps.` |
| `CreateTable` on a database with a type mapper, for a column given no type | `No column type for 'X' on 'Y'. Declare one with [Column(TypeName = "...")], or return one from GetColumnType on the type mapper of the database.` |
| `QueryKey`, `QueryKeys` or `DeleteKey` on a type without exactly one key column | `X : Must have exactly one key, found N` |
| `NewKey<TKey>()` on a type whose keys have no [key generator](keys.md#newkey) | `InvalidOperationException: 'X' has no key generator: no key has one, so NewKey has nothing to make.` |
| A key generator that cannot serve the key (its key type fits neither the property nor its stored type) | `DatabaseException` naming the property and the generator, when the table is first described, or at host start for an entity configured in code |
| `Query`, `QuerySingle`, `QueryStream` or `Execute` given a `null` text | `ArgumentNullException` naming `sql` (a stream throws when first enumerated) |
| An entity without a public parameterless constructor, read by the run-time reader | `X has no public parameterless constructor, so a read cannot create it.` (before 6.7.0: a Roslyn compile error) |
| A mapped static property or indexer | `X.Y is static or an indexer, so a read cannot fill it. Mark it [Ignore].` (before 6.7.0: a Roslyn compile error) |
| A connection that is not a `SqlConnection` given to the SQL Server provider | `SqlConnection required. 'Y' received.` |
| `UpdateColumn` with a column the entity does not have, or a key column | `ArgumentException: Column 'x' not found or is a key column.` |
| `Upsert` or `InsertIfNotExists` refused: a null `match` value, no key and no `match`, a match the server cannot honour | `ArgumentException`, `InvalidOperationException` or `NotSupportedException`: see [the list](insert-update-delete.md#upsert-and-insertifnotexists) |

Other things that surface from the database or the reader:

| Situation | What you see |
|---|---|
| Missing schema | `SqlException: The specified schema name "x" either does not exist...` |
| `DropTable` on a missing table | `SqlException` (use `DropTableIfExists`) |
| A `SELECT` that lacks a column the class needs | `IndexOutOfRangeException` whose message is the column name |
| A `NULL` in a `Required` column | `SqlNullValueException` |
| Column type different from the property type | `InvalidCastException`; see [Type mapping](type-mapping.md) |
| A get-only property that is not `[Ignore]`d | On the first read of the type, a `DatabaseException`: `X.Y has no public setter, so a read cannot fill it. Mark it [Ignore] ... or give it a setter.` (before 6.6.0: a Roslyn `CS0200`) |
| A value the type cannot hold (`TimeSpan` over a day, `NaN`, a `decimal` over the declared precision) | An exception from the server or the driver; the value is not truncated silently (except the cases listed in [Type mapping](type-mapping.md), such as extra decimals, which are rounded) |

## Logging

A database logs through the logger it was registered with (the container's `ILoggerFactory`, category
`cl2j.Database`), at the levels of its `DatabaseOptions`, for every operation: the raw SQL ones, the table views and
the sessions.

| What | Level |
|---|---|
| The text of every statement a table view runs (DDL, `Insert`, `Update`, `Delete`, queries), and the row count and duration of a query | `DatabaseOptions.TraceLevel` (default `Trace`) |
| A failure: the exception is logged, then rethrown | `DatabaseOptions.ExceptionLevel` (default `Debug`) |

- The exception entry of `Query`, `QuerySingle` and `Execute` includes the SQL and
  `parameters={param}`, so **parameter values can reach the logs** (the entry for `Insert`/`Update`/`DeleteKey`
  names only the type). Treat that log level accordingly, or filter the category. A `Sql(...)` statement logs its
  text with placeholders and never the values.
- Exceptions are logged at `ExceptionLevel`, which defaults to `Debug`: with a typical `Information` minimum
  nothing is written. Set `ExceptionLevel = LogLevel.Error` to see failures. The exception is always rethrown.
  A cancellation you asked for is not a failure and is not logged.
- The category is `cl2j.Database`; filter it in `Logging:LogLevel`. Two databases have two loggers and two sets of
  levels: nothing is shared between them.

<!-- compiled: ErrorsAndDiagnostics1 -->
```cs
services.AddSqlServerDatabase(o =>
{
    o.ConnectionString = connectionString;
    o.TraceLevel = LogLevel.Debug;            // the text of every statement of a table view
    o.ExceptionLevel = LogLevel.Error;        // a failure is logged here, then rethrown
});
```

## Seeing the SQL

`database.Table<T>().BuildSelectStatement()` shows the `SELECT` for a type. The DDL, insert, update and delete text goes to
the trace log above. Tests that assert statement text without a server live in `StatementGenerationTests`,
`QueryByKeyStatementTests` and `SqlServerFormatterTests`.
