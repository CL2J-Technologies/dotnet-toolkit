# Queries

All queries return `List<T>`, `T?`, `bool` or, for the streaming ones, `IAsyncEnumerable<T>`, and map rows with the generated reader (see
[Entities and attributes](entities-and-attributes.md)). `IDatabase` opens a connection per call; the same
methods exist on a `DbConnection` and on a [session](sessions.md), which holds one connection for several operations.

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

### On a session

A [session](sessions.md) has the same raw SQL members, on its own connection and in its transaction, if it has one:

```cs
await using var session = await database.BeginTransaction();

var cheap = await session.Query<Product>("SELECT * FROM [Product] WHERE [Price] < @max", new { max = 20m });
var one = await session.QuerySingle<Product>("SELECT TOP 1 * FROM [Product] WHERE [Name] = @n", new { n = "x" });
int raised = await session.Execute("UPDATE [Product] SET [Price] = [Price] * 1.1 WHERE [Price] < @max", new { max = 20m });
await foreach (var product in session.QueryStream<Product>("SELECT * FROM [Product] ORDER BY [Name]"))
    Console.WriteLine(product.Name);

await session.Commit();
```

- The rows are read, the parameters bound and the failures logged as on `IDatabase`. There is no `DbTransaction`
  argument: the session's own is used, and a session without one runs outside any.
- Finish enumerating a `QueryStream` before the next operation of the session: the reader holds the connection.

Proven by `Raw_SQL_on_a_session_takes_its_parameters_and_runs_in_its_transaction` and
`QueryStream_on_a_session_reads_the_rows_of_its_transaction` (`SessionTestsBase`, three servers), and
`The_raw_operations_of_a_session_return_what_the_server_answered` (`DatabaseSessionTests`).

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

## Interpolated SQL: `Sql(...)`

`Sql(...)` takes the statement as an interpolated string and sends **every hole as a parameter**, never as text.
It is on `IDatabase` and on a [session](sessions.md), and returns a statement with the four operations of raw SQL:

```cs
var min = 20m;
var cheap = await database.Sql($"SELECT * FROM [Product] WHERE [Price] < {min} ORDER BY [Name]").Query<Product>();
var one = await database.Sql($"SELECT TOP 1 * FROM [Product] WHERE [Name] = {name}").QuerySingle<Product>();
int deleted = await database.Sql($"DELETE FROM [Product] WHERE [Price] < {min}").Execute();

await foreach (var product in database.Sql($"SELECT * FROM [Product] WHERE [Price] < {min}").QueryStream<Product>())
    Console.WriteLine(product.Name);

await using var session = await database.BeginTransaction();
await session.Sql($"UPDATE [Product] SET [Price] = {min} WHERE [Id] = {id}").Execute();   // in the session's transaction
```

The text sent to the server is `SELECT * FROM [Product] WHERE [Price] < @p0 ORDER BY [Name]`, with one parameter
holding `20m`. The parameters are named `@p0`, `@p1`, ... in order, with the marker of the provider; a name the text
already uses is never generated (`DECLARE @p0 ...` in the text makes the library write `@p_0`). A value used in two
holes is two parameters. Every operation takes a `CancellationToken`, last and optional. A statement can be run again,
and a stream runs nothing until the first row is read.

From `IDatabase`, each operation opens a connection from the pool and closes it, as `Query` does. From a session it
runs on the session's connection, in its transaction, and after its check that the connection is open and the
transaction has not ended.

Proven by `SqlInterpolationTests` (what each provider's text and parameters are:
`One_hole_becomes_one_parameter_named_by_the_convention_of_the_command_builder`,
`Several_holes_become_parameters_in_order_and_a_value_used_twice_is_two_parameters`,
`Each_provider_names_the_parameters_with_its_own_marker`, `A_name_the_text_already_uses_is_never_generated_whatever_its_case`,
`A_statement_runs_again_with_the_same_text_and_values`, `A_stream_runs_nothing_until_it_is_enumerated`,
`On_a_database_each_operation_opens_a_connection_and_disposes_it`, `Every_command_of_a_transaction_session_carries_its_transaction`)
and, against SQL Server, MySQL and PostgreSQL, by `InterpolatedSqlTestsBase` (`Query_reads_the_rows_its_parameters_select`,
`QuerySingle_reads_the_row_its_parameter_selects_or_nothing`, `QueryStream_streams_the_rows_its_parameters_select`,
`Execute_writes_every_value_as_a_parameter_a_null_included`, `On_a_session_every_operation_runs_in_its_transaction`,
`On_a_committed_session_the_rows_it_wrote_persist`).

### `Sql(...)` or `Query<T>(string, object)`

| | `Sql($"...")` | `Query<T>(sql, new { ... })` |
|---|---|---|
| Values | The holes, written where they are used. | An anonymous object, named in the text (`@max`). |
| Use it when | The values are variables in scope and the statement is short: the value sits beside its place in the text. | The text is a constant, is shared or reused, comes from `BuildSelectStatement`, or uses one value several times by name. |
| Typing | A hole takes the type of its expression. | A property takes the type of the property. |
| A table or column name | Written in the text, never a hole. | Written in the text. |

**An interpolated string passed to `Query<T>(string)`, `QuerySingle<T>(string)`, `Execute(string)` or
`QueryStream<T>(string)` is still plain text**: the values are written into the SQL, which is the way to get a SQL
injection. Nothing changed for those members, and only `Sql` takes the interpolated form. Write `database.Sql($"...")`,
not `database.Query<T>($"...")`.

Proven by `An_interpolated_string_passed_to_the_raw_Query_of_a_database_still_binds_to_its_string_overload`,
`An_interpolated_string_passed_to_the_raw_Query_of_a_session_still_binds_to_its_string_overload` and
`Only_Sql_takes_the_interpolated_handler`.

### A hole is a value, never text

A value that holds a quote, a comment marker or a whole `DROP TABLE` is compared as a value: it is not SQL.
There is **no hole that splices text** (no "raw" hole). A table or column name cannot be a parameter in any case, and
a hole that could splice text would be the injection `Sql` exists to avoid. When a name must vary, choose it from a
list of names you wrote, build the text yourself and pass the values as parameters of `Query<T>(string, object)`; for
another table that holds the same class, ask its view: `database.Table<T>("CustomerArchive")`
(see [Another table](extending.md#another-table)). Doubled braces (`{{`, `}}`) are one brace in the SQL, as in any
interpolated string.

```cs
var attack = "x'; DROP TABLE [Product]; --";
var none = await database.Sql($"SELECT * FROM [Product] WHERE [Name] = {attack}").Query<Product>();   // compared as a value: no row
```

**Never quote a hole, and put the `%` in the value for `LIKE`:**

```cs
var term = "tea";
var like = await database.Sql($"SELECT * FROM [Product] WHERE [Name] LIKE {"%" + term + "%"}").Query<Product>();
```

`LIKE '%{term}%'` would compare with the text `%@p0%`, never with the value: that form is not caught, because the text
before the hole ends with `%`, not with a quote. `'{term}'` (a quote on each side of the hole) is refused.

Proven by `An_injection_attempt_in_a_hole_is_a_value_not_text`, `A_value_holding_a_quote_and_braces_is_a_parameter_and_doubled_braces_of_the_text_reach_SQL_as_one`,
`A_constant_string_hole_is_still_a_parameter`, and, on the three servers,
`An_injection_attempt_in_a_hole_is_compared_as_a_value_never_run_as_SQL` and
`Doubled_braces_of_the_text_reach_the_server_as_one_and_braces_in_a_value_stay_in_the_value`.

### What is refused

Each refusal is an `ArgumentException` thrown **as the string is built**, before anything is sent:

| You wrote | Why it is refused | Write instead |
|---|---|---|
| `WHERE [Code] = '{code}'` | A hole directly enclosed in single quotes: the quoted placeholder would be text, never the value. | `WHERE [Code] = {code}` |
| `{id}abc`, `{id}_x`, `{id}1`, `{id}.x` | The text right after a hole starts with a character that would continue its parameter name: a letter, a digit, `_`, `# Queries

All queries return `List<T>`, `T?`, `bool` or, for the streaming ones, `IAsyncEnumerable<T>`, and map rows with the generated reader (see
[Entities and attributes](entities-and-attributes.md)). `IDatabase` opens a connection per call; the same
methods exist on a `DbConnection` and on a [session](sessions.md), which holds one connection for several operations.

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

### On a session

A [session](sessions.md) has the same raw SQL members, on its own connection and in its transaction, if it has one:

```cs
await using var session = await database.BeginTransaction();

var cheap = await session.Query<Product>("SELECT * FROM [Product] WHERE [Price] < @max", new { max = 20m });
var one = await session.QuerySingle<Product>("SELECT TOP 1 * FROM [Product] WHERE [Name] = @n", new { n = "x" });
int raised = await session.Execute("UPDATE [Product] SET [Price] = [Price] * 1.1 WHERE [Price] < @max", new { max = 20m });
await foreach (var product in session.QueryStream<Product>("SELECT * FROM [Product] ORDER BY [Name]"))
    Console.WriteLine(product.Name);

await session.Commit();
```

- The rows are read, the parameters bound and the failures logged as on `IDatabase`. There is no `DbTransaction`
  argument: the session's own is used, and a session without one runs outside any.
- Finish enumerating a `QueryStream` before the next operation of the session: the reader holds the connection.

Proven by `Raw_SQL_on_a_session_takes_its_parameters_and_runs_in_its_transaction` and
`QueryStream_on_a_session_reads_the_rows_of_its_transaction` (`SessionTestsBase`, three servers), and
`The_raw_operations_of_a_session_return_what_the_server_answered` (`DatabaseSessionTests`).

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

, `@`, `#` or `.`. | A space or an operator: `{id} abc`, `{id} + 1`. |
| `{a}{b}` | Two holes side by side would read as one name. | `{a}, {b}` or `{a} + {b}`. |
| `{price:N2}`, `{name,10}` | A format specifier or an alignment would be ignored: the server receives the value, not its text. | Format the value in code before the hole. |
| `{ids}` where `ids` is a list or an array | A hole is one parameter. (A `string` and a `byte[]` are one value each and are accepted.) | `Table<T>().QueryKeys(ids)` for a list of keys. |

Text that ends with a name character right before a hole (`x{a}`, `@{a}`) is not refused: on SQL Server it names a
parameter that does not exist, which is an error, never a different value. A cast right after a hole is fine
(`{"5"}::int` on PostgreSQL), as are `)`, `,`, a space, an operator and a newline. An apostrophe elsewhere in the text
(`-- don't`, `'it''s'`) is not looked at.

Proven by `A_hole_enclosed_in_quotes_is_refused`, `A_hole_followed_by_a_character_that_continues_its_parameter_name_is_refused`,
`A_digit_after_the_second_of_eleven_holes_is_refused_rather_than_read_as_the_eleventh`, `Two_adjacent_holes_are_refused`,
`A_hole_followed_by_a_space_a_parenthesis_a_comma_an_operator_a_cast_or_nothing_is_accepted`,
`An_apostrophe_elsewhere_in_the_text_is_accepted`, `A_format_specifier_on_a_hole_is_refused`,
`An_alignment_on_a_hole_is_refused`, `An_alignment_and_a_format_specifier_on_a_hole_are_refused` and
`A_collection_hole_is_refused_naming_its_type_and_QueryKeys` (`SqlInterpolationTests`); on PostgreSQL the cast case is
run against a server (`A_cast_right_after_a_hole_applies_to_its_value`).

### Nulls and optional filters

A `null` is sent as a database null **declared with the type of its hole**: `int? x = null` is an `int` null, a
`string?` a string null. That is what lets one text serve with and without a value:

```cs
int? maxPrice = null;                                       // or a value
var rows = await database.Sql($"SELECT * FROM [Product] WHERE ({maxPrice} IS NULL OR [Price] <= {maxPrice})").Query<Product>();
```

With `maxPrice` null the condition is true and every row is returned; with a value it filters. PostgreSQL refuses a
parameter whose type it cannot determine (`42P18`), which is why the null is typed. A hole written as the literal
`{null}` has no type: it keeps the provider's own default declaration, so give the null a variable of its type.

Proven on the three servers by `An_optional_filter_on_a_nullable_int_reads_every_row_when_null_and_filters_when_set` and
`An_optional_filter_on_a_nullable_string_reads_every_row_when_null_and_filters_when_set`, and without a server by
`A_null_hole_of_a_value_type_is_declared_as_a_value_of_its_type`, `A_null_hole_of_a_reference_type_is_declared_as_a_value_of_its_type`,
`A_null_hole_of_a_type_with_a_handler_is_declared_as_what_the_handler_stores`,
`A_null_hole_of_a_type_the_provider_cannot_declare_keeps_the_default_of_the_provider` and
`An_untyped_null_hole_keeps_the_default_of_the_provider`.

### Collections, enums, handlers

- **A list in a hole is refused in 7.0**, with a message naming `Table<T>().QueryKeys`, which reads the rows of a
  list of keys in batches.
- An enum is sent as its `Int32` value, a `DateTime` as `datetime2`, as for the other parameters
  (see [Parameters](parameters-and-plan-cache.md)). 17 types are proven one by one
  (`A_hole_of_each_supported_type_is_bound_as_a_parameter_holding_the_value_of_that_type`, `An_enum_hole_is_bound_as_its_Int32_value`).
- **A value of a type that has a [type handler](type-handlers.md) is sent as the value the handler stores**
  (`A_hole_of_a_type_with_a_handler_is_sent_as_its_stored_value`). Only that: unlike a property of an entity, a hole
  does not go through the provider's parameter preparation of the handler. A handler that needs its parameter
  declared in a particular way is not served by a hole; use the entity's own operations for it.

### Logging

The trace shows the text with its placeholders and never the values; a failure is logged at
`DatabaseOptions.ExceptionLevel` with the text, never the values, and a cancellation you asked for is not logged. A
database built without a command builder refuses `Sql` (see [Sessions](sessions.md#a-database-without-a-command-builder)).

Proven by `On_a_database_the_trace_shows_the_text_with_its_placeholders_never_the_values`,
`On_a_session_the_trace_shows_the_text_with_its_placeholders_never_the_values`,
`On_a_database_a_failure_is_logged_at_the_exception_level_with_the_text_and_never_the_values`,
`On_a_session_a_failure_is_logged_at_the_exception_level_with_the_text_and_never_the_values` and
`A_database_built_without_a_command_builder_refuses_Sql_naming_its_type_and_logs_it`.

## `AnsiString`: a `varchar` parameter

A `string` is sent as `nvarchar`. Compared with a `varchar` column, SQL Server converts the **column**, and a
converted column cannot be seeked: the index is still there, and the query scans it. Nothing fails and the answer is
correct; the query only gets slower as the table grows. For the key columns of an entity the library already declares
the parameter `varchar`; raw SQL has no column to read it from, so you say it, with `AnsiString`:

```cs
var part = await database.Query<Part>("SELECT * FROM [Part] WHERE [Code] = @code", new { code = new AnsiString(code) });
var same = await database.Sql($"SELECT * FROM [Part] WHERE [Code] = {new AnsiString(code)}").QuerySingle<Part>();
await database.Execute("UPDATE [Part] SET [Label] = @label WHERE [Code] = @code", new { label, code = new AnsiString(code, 20) });
```

It works as a property of the anonymous object of `Query`, `QuerySingle`, `QueryStream` and `Execute` (database or
session), and as a hole of `Sql(...)`.

- **It is written out each time.** `AnsiString` is a value wrapper, `new AnsiString(value, length)`, with no implicit
  conversion from `string` and no option that makes every string ANSI: an ANSI parameter loses every character its code
  page cannot hold, and a write of text to an `nvarchar` column would lose them silently. Use it for a code or an
  identifier compared with a `varchar` column, never for text a person wrote.
- **`Length`** is the declared length of the parameter in characters; `-1` declares `max`. Without it, the parameter is
  declared 8000 long, or `max` beyond, so one declaration serves values of any length (the plan cache stays small). A
  `Length` shorter than the value is refused with an `ArgumentException` that names the parameter, and nothing is written
  (a value is never cut silently); so are a `Length` of 0 and one below -1.
- **`Length` counts characters, while `varchar(n)` counts bytes** on a code page where a character takes more than one
  byte. There the two do not mean the same thing; leave `Length` off, or set it from the column, and check a value that
  is close to the limit. No test covers a multi-byte code page.
- **A `null` is a database null declared as an ANSI string**, whether `Value` is null or an `AnsiString?` is: the optional
  filter `({code} IS NULL OR [Code] = {code})` works with an `AnsiString?` hole.
- **PostgreSQL and MySQL** have no ANSI string parameter of their own: it is sent as text there, which changes nothing
  for the value, and there is no index to preserve by it.
- A plain `string` hole or property is unchanged: still `nvarchar`.

Proven by `AnsiStringTests` (`An_AnsiString_property_is_bound_as_varchar_at_the_ansi_size`, `A_plain_string_property_is_still_bound_as_nvarchar`,
`Strings_of_different_lengths_are_declared_alike`, `A_value_longer_than_the_ansi_size_is_declared_max_and_kept_whole`,
`A_Length_is_the_declared_size`, `A_Length_of_minus_one_declares_max`, `A_Length_shorter_than_the_value_is_refused_rather_than_cutting_it`,
`A_Length_that_is_neither_positive_nor_minus_one_is_refused`, `A_null_value_is_a_database_null_declared_as_an_ansi_string`,
`A_nullable_AnsiString_that_is_null_is_a_database_null_declared_as_an_ansi_string`, `There_is_no_implicit_conversion_from_string`,
`An_AnsiString_hole_of_Sql_is_bound_as_an_ansi_parameter`, `A_plain_string_hole_is_still_bound_as_unicode`) and, on the three
servers, by `AnsiParameterTestsBase` (`An_AnsiString_in_a_parameter_object_selects_the_row_it_names`,
`An_AnsiString_in_a_parameter_object_is_written_whole`, `An_AnsiString_in_a_parameter_object_streams_the_row_it_names`,
`A_null_AnsiString_is_written_as_a_database_null`, `A_Length_shorter_than_the_value_is_refused_and_nothing_is_written`,
`An_AnsiString_hole_of_Sql_selects_and_writes_its_value`, `An_optional_AnsiString_filter_reads_every_row_when_null_and_filters_when_set`,
`An_AnsiString_in_a_session_runs_in_its_transaction`).

### Performance: the index stays seekable

On SQL Server, against a `varchar` key column, the plan the server chose (read from its plan cache by
`AnsiParameterPlanTests`, a 20-row table, SQL Server 2022):

| Parameter | Plan operator | Estimated cost | `CONVERT_IMPLICIT` on the column |
|---|---|---|---|
| `new AnsiString(code)` | Clustered Index **Seek** | 0.0032831 | no |
| a plain `string` | Clustered Index **Scan** | 0.003304 | yes |

The same holds for an `AnsiString` hole of `Sql(...)` and for an `AnsiString` with a `Length`. The operator is the
proof: at 20 rows the two costs are nearly equal because a scan over 20 rows is cheap, and the difference grows with the
table. The only larger-table figure measured in this repository is the one for entity key columns in
[Parameters and the plan cache](parameters-and-plan-cache.md) (34,235 logical reads against 3 on a million rows), the
same `nvarchar`-against-`varchar` conversion; no figure was measured for `AnsiString` at that size, and none is quoted.

Proven by `AnsiParameterPlanTests` on SQL Server: `An_AnsiString_parameter_seeks_the_index`,
`A_plain_string_parameter_converts_the_column_and_scans` (the control: same table, text and value, only the parameter
type differs), `An_AnsiString_hole_of_Sql_seeks_the_index_and_a_plain_string_hole_scans` and
`An_AnsiString_with_a_Length_still_seeks_the_index`.

Sessions have a performance note too: several operations on one [session](sessions.md#one-connection-for-several-operations)
reuse one connection instead of opening one per call.

## What is not here

No joins or LINQ (write the SQL), no paging helper, no multi-result sets, no change tracking. A column is always read with the **exact** type of the property:
see [Type mapping](type-mapping.md#reading-tables-the-library-did-not-create).

## Cancellation and transactions

The `DbConnection` methods have overloads taking a `CancellationToken` and an optional `DbTransaction`.
`IDatabase` methods take neither. See [Transactions](transactions.md); a [session](sessions.md) carries its transaction, so its
methods take none.

A [table view](extending.md#another-table) takes the token as the last argument of each query, on a
connection or a database, and carries the transaction it was made with. `Query(filter)` refuses a
`CancellationToken` as its filter.
