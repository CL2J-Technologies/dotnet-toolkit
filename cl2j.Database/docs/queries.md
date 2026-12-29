# Queries

All queries return `List<T>`, `T?`, `bool` or, for the streaming ones, `IAsyncEnumerable<T>`, and map rows with the generated reader (see
[Entities and attributes](entities-and-attributes.md)). The queries of an entity are on the view of its table,
`Table<T>()`, of a database or of a [session](sessions.md); raw SQL is on the database and the session themselves.
A database opens a connection per call; a session holds one connection for several operations.

The examples use these four entities:

<!-- compiled: Queries0 -->
```cs
[Table("Customer")]
public sealed class Customer
{
    [Column(Name = "Id", IsKey = true, Length = 36)]
    public string Id { get; set; } = string.Empty;

    [Column(Name = "Name", Length = 100)]
    public string Name { get; set; } = string.Empty;

    [Column(Name = "Email", Length = 200)]
    public string? Email { get; set; }

    [Column(Name = "CreatedAt")]
    public DateTimeOffset CreatedAt { get; set; }
}

[Table("Product")]
public sealed class Product
{
    [Column(Name = "Name", IsKey = true, Length = 100)]
    public string Name { get; set; } = string.Empty;

    [Column(Name = "Price", Length = 18, Decimals = 2)]
    public decimal Price { get; set; }
}

[Table("Order")]
public sealed class Order
{
    [Column(Name = "Id", IsKey = true, Length = 36)]
    public string Id { get; set; } = string.Empty;

    [Column(Name = "Total", Length = 18, Decimals = 2)]
    public decimal Total { get; set; }
}

[Table("Part")]
public sealed class Part
{
    [Column(Name = "Code", IsKey = true, Length = 20)]
    public string Code { get; set; } = string.Empty;

    [Column(Name = "Label", Length = 100)]
    public string Label { get; set; } = string.Empty;
}
```

<!-- compiled: Queries14 -->
```cs
await database.Table<Customer>().CreateTableIfRequired();
await database.Table<Product>().CreateTableIfRequired();
await database.Table<Order>().CreateTableIfRequired();
await database.Table<Part>().CreateTableIfRequired();
```

## By example

<!-- compiled: Queries1 -->
```cs
var customers = database.Table<Customer>();
var all = await customers.Query();                                       // every row
var ada = await customers.Query(new { Name = "Ada" });                   // WHERE [Name] = @Name
var both = await customers.Query(new { Name = "Ada", Email = "ada@example.com" });   // AND
var one = await customers.QuerySingle(new { Id = id });                  // first row, or null
bool there = await customers.Exists(new { Id = id });
```

- The properties of the anonymous object become equality tests, combined with `AND`. Values are
  parameters, each bound as the column it names: a `string` on a `varchar` key, or on a column declared `varchar`, is
  sent as `varchar`. See [Filters, raw SQL and `varchar` columns](parameters-and-plan-cache.md#filters-raw-sql-and-varchar-columns).
- The property names must match **column names** (the `[Column(Name = ...)]` name when there is one).
- **There is no `LIKE`, range, `OR` or `IN` in a query by example.** Use SQL for those.
- **A `null` property matches nothing.** `new { Name = (string?)null }` becomes `= NULL`, which is never
  true. Write `WHERE [Name] IS NULL` yourself. (A `null` example object, `Query((object?)null)`, returns every
  row.)
- `Exists` returns `true` when at least one row matches.
- `QuerySingle` and `Exists` read one row: since 7.1, on SQL Server the statement the library writes starts with
  `SELECT TOP (1)`, on PostgreSQL it ends with `LIMIT 1`. MySQL's text is that of `Query`. Without an
  `ORDER BY` the server chooses which of several matching rows comes first.
- SQL you write is sent as written: `QuerySingle<T>(sql)` reads the first row of whatever the statement
  returns, so ask for one row in it (`TOP (1)`, or `LIMIT 1`).

## By key

<!-- compiled: Queries2 -->
```cs
var one = await database.Table<Customer>().QueryKey(id);              // null when absent
var some = await database.Table<Customer>().QueryKeys([id, "other"]); // an IN (...) list
```

See [Keys](keys.md#reading-and-deleting-by-key) for the single-key requirement and the batching.

## Raw SQL

<!-- compiled: Queries3 -->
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

`BuildSelectStatement(sql)` on the view of a table returns the `SELECT` the library would build for it, followed by your own text:

<!-- compiled: Queries4 -->
```cs
var sql = await database.Table<Customer>().BuildSelectStatement("WHERE [CreatedAt] > @since ORDER BY [CreatedAt] DESC");
var recent = await database.Query<Customer>(sql, new { since = DateTimeOffset.UtcNow.AddDays(-7) });
```

Raw SQL is never rewritten: it reads the table it names, whatever `MapTable` says. To start a statement on
[another table](extending.md#another-table), ask its view:

<!-- compiled: Queries5 -->
```cs
var archive = database.Table<Customer>("CustomerArchive");
await archive.CreateTableIfRequired();
var sql = await archive.BuildSelectStatement("WHERE [CreatedAt] > @since");
var recent = await database.Query<Customer>(sql, new { since = DateTimeOffset.UtcNow.AddDays(-7) });
```

### On a session

A [session](sessions.md) has the same raw SQL members, on its own connection and in its transaction, if it has one:

<!-- compiled: Queries6 -->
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
`QueryStream` hands the rows over **one at a time, while the reader is still reading**: memory stays flat
whatever the size of the result, and the first rows arrive before the query is done.

<!-- compiled: Queries7 -->
```cs
await foreach (var order in database.QueryStream<Order>("SELECT * FROM [Order] ORDER BY [Id]", cancellationToken: cancellationToken))
    Console.WriteLine(order.Id);

await foreach (var customer in database.Table<Customer>().QueryStream(new { Name = "Ada" }, cancellationToken))   // by example
    Console.WriteLine(customer.Id);

await foreach (var customer in database.Table<Customer>().QueryStream(cancellationToken))        // every row
    Console.WriteLine(customer.Name);
```

The overloads mirror `Query`: SQL with parameters on the database or the session, no argument or an example object on
the view of a table. Each takes a trailing `CancellationToken`. Cancel either by passing the
token or with `.WithCancellation(token)`; the enumeration then throws `OperationCanceledException`.

**The connection and the reader stay open for the whole enumeration.** They are released when it ends, in
every way it can end: the last row, a `break` or `return` out of the loop, an exception, or a cancellation.
`await foreach` does this for you; if you drive the enumerator by hand, dispose it. An enumerator that is
abandoned keeps its connection, and the pool eventually runs dry.

- **On a database**, `QueryStream` opens a connection when the enumeration starts and disposes it when it ends. Do
  not keep the stream around between requests. The raw-SQL `QueryStream` has a default implementation on the
  interface so that a class that implements `IDatabase` keeps compiling; the default does not stream, it buffers the
  result of `Query` and yields it. `BaseDatabase`, and so every provider database, streams for real.
- **On a session**, `QueryStream` uses the connection and the transaction of the session. While the loop runs, a
  reader is open on that connection: the session cannot run another command from inside the loop (unless the
  provider supports multiple active result sets and the connection string turns them on). Collect what you need,
  or use a second connection.
- **A `null` text is refused**: `QueryStream<T>(null)` throws an `ArgumentNullException` naming `sql` when it is
  first enumerated, as `Query`, `QuerySingle` and `Execute` throw it when called.
- **Performance: `Query` against `QueryStream`.** Measured with 7.0 on SQL Server, reading 10,000 rows of one table ([benchmark tables](../../benchmarks/README.md#list-select-all-rows)): `Query` took 4.61 ms and allocated 1,665 KB, `QueryStream` took 4.43 ms and allocated 1,791 KB, about 8 percent more in total. The difference that matters at that size is the memory held at once: `QueryStream` shows no generation 1 or generation 2 collection in that run, where `Query` shows 125 and 39 per 1,000 operations, because no list of 10,000 rows is ever built. At 1 row the two cost 689 and 650 us, and at 100 rows 702 and 687 us: differences of that size are within the noise of the runs, and at 1 row the order was the other way round in 6.7.0. Peak memory was not measured, so there is no figure for it, and one run on one machine reads as a ratio, not as a promise: the benchmark page has the conditions. Use `Query` for a result you will hold anyway, and `QueryStream` for one you can handle row by row.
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

<!-- compiled: Queries8 -->
```cs
var cutoff = DateTimeOffset.UtcNow.AddYears(-1);
int deleted = await database.Execute("DELETE FROM [Customer] WHERE [CreatedAt] < @cutoff", new { cutoff });
```

## Interpolated SQL: `Sql(...)`

`Sql(...)` takes the statement as an interpolated string and sends **every hole as a parameter**, never as text.
It is on `IDatabase` and on a [session](sessions.md), and returns a statement with the four operations of raw SQL:

<!-- compiled: Queries9 -->
```cs
var min = 20m;
var name = "tea";
var cheap = await database.Sql($"SELECT * FROM [Product] WHERE [Price] < {min} ORDER BY [Name]").Query<Product>();
var one = await database.Sql($"SELECT TOP 1 * FROM [Product] WHERE [Name] = {name}").QuerySingle<Product>();
int deleted = await database.Sql($"DELETE FROM [Product] WHERE [Price] < {min}").Execute();

await foreach (var product in database.Sql($"SELECT * FROM [Product] WHERE [Price] < {min}").QueryStream<Product>())
    Console.WriteLine(product.Name);

await using var session = await database.BeginTransaction();
await session.Sql($"UPDATE [Product] SET [Price] = {min} WHERE [Name] = {name}").Execute();   // in the session's transaction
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

<!-- compiled: Queries10 -->
```cs
var attack = "x'; DROP TABLE [Product]; --";
var none = await database.Sql($"SELECT * FROM [Product] WHERE [Name] = {attack}").Query<Product>();   // compared as a value: no row
```

**Never quote a hole, and put the `%` in the value for `LIKE`:**

<!-- compiled: Queries11 -->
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
| `{id}abc`, `{id}_x`, `{id}1`, `{id}.x` | The text right after a hole starts with a character that would continue its parameter name: a letter, a digit, `_`, `$`, `@`, `#` or `.`. | A space or an operator: `{id} abc`, `{id} + 1`. |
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

<!-- compiled: Queries12 -->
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
`A_null_hole_of_a_type_the_provider_cannot_declare_is_refused_as_a_null_property_of_that_type_is` (a hole of a type no provider and no handler knows is refused, as a property of it is) and
`An_untyped_null_hole_keeps_the_default_of_the_provider`.

### Collections, enums, handlers

- **A list in a hole is refused in 7.0**, with a message naming `Table<T>().QueryKeys`, which reads the rows of a
  list of keys in batches.
- An enum is sent as its `Int32` value, a `DateTime` as `datetime2`, as for the other parameters
  (see [Parameters](parameters-and-plan-cache.md)). 17 types are proven one by one
  (`A_hole_of_each_supported_type_is_bound_as_a_parameter_holding_the_value_of_that_type`, `An_enum_hole_is_bound_as_its_Int32_value`).
- **A hole binds as a property of an anonymous parameter object of the same type does.** A value of a type that has a
  [type handler](type-handlers.md) is sent as the value the handler stores, and the handler's `PrepareParameter` runs
  on its parameter, so a handler that types its parameter (`jsonb` on PostgreSQL) works as a hole, with no cast in the
  text. The handler is the one the database registered or the one its type mapper gives, so a type that only the
  mapper serves works as a hole too. The parameter is declared as the property's would be: same type, same size, and
  a null declared as the stored type. A hole known only as an `object` is served by the type of its value.
- **What a handler or a type mapper sees of a hole.** A hole has no column of its own, so they are shown the column a
  property of the hole's type has in an anonymous parameter object: named `Value`, with the type of the hole, and no
  key. A type mapper that chooses by the name of the column cannot choose for a hole; one that chooses by the type of
  the property can.

Proven without a server by `A_hole_of_a_built_in_type_is_declared_as_a_property_of_that_type_is`,
`A_null_hole_is_declared_as_a_null_property_of_that_type_is`, `A_hole_of_a_type_with_a_handler_is_bound_as_a_property_of_that_type_is`,
`A_hole_is_prepared_by_its_handler_once_with_a_column_of_its_type`, `A_hole_whose_handler_converts_a_built_in_type_is_converted_once`,
`A_hole_is_served_by_the_type_mapper_of_the_database_as_a_property_is` and `A_hole_is_never_taken_for_a_key_whatever_the_key_convention_says`;
and on the three servers by `InterpolatedSqlTypeHandlingTestsBase`
(`A_hole_is_prepared_by_the_handler_of_its_type_as_a_property_of_a_parameter_object_is`,
`A_hole_of_a_type_only_the_type_mapper_serves_is_stored_as_a_property_of_a_parameter_object_is`) and, on PostgreSQL, by
`A_hole_of_a_type_whose_handler_sets_jsonb_is_written_as_the_property_of_a_parameter_object_is`.

### Logging

The trace shows the text with its placeholders and never the values; a failure is logged at
`DatabaseOptions.ExceptionLevel` with the text, never the values, and a cancellation you asked for is not logged. The table views log the same way.

Proven by `On_a_database_the_trace_shows_the_text_with_its_placeholders_never_the_values`,
`On_a_session_the_trace_shows_the_text_with_its_placeholders_never_the_values`,
`On_a_database_a_failure_is_logged_at_the_exception_level_with_the_text_and_never_the_values`,
and `On_a_session_a_failure_is_logged_at_the_exception_level_with_the_text_and_never_the_values`.

## `AnsiString`: a `varchar` parameter

A `string` is sent as `nvarchar`. Compared with a `varchar` column, SQL Server converts the **column**, and a
converted column cannot be seeked: the index is still there, and the query scans it. Nothing fails and the answer is
correct; the query only gets slower as the table grows. For the key columns of an entity, and for filters on columns declared `varchar`, the
library already declares the parameter `varchar` for a value of ASCII characters, and leaves any
other to `nvarchar`. Raw SQL has no column to read it from, so you say it, with `AnsiString`:

<!-- compiled: Queries13 -->
```cs
var code = "P-100";
var label = "Bolt";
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
- **It is what you ask for.** An `AnsiString` is declared `varchar` whatever it holds. A character the database's code
  page does not hold is replaced by `?` or by a look-alike before the server compares or writes the value, so the
  statement can read or change the row of another value. Pass a plain `string` when the value may hold such a character.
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
proof: at 20 rows the two costs are nearly equal because a scan over 20 rows is cheap. A seek goes straight to the rows
it wants and a scan reads the table; nothing was measured on a larger table, so no figure is quoted. The same conversion
for the key columns of an entity is explained in [Parameters and the plan cache](parameters-and-plan-cache.md).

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

The raw SQL members of a session take a `CancellationToken`; those of a database take none, except `QueryStream`.
A [table view](extending.md#another-table) takes the token as the last argument of each operation, and carries
the transaction of the session it was made on. See [Transactions](transactions.md); a [session](sessions.md)
carries its transaction, so no operation takes one. `Query(filter)` refuses a `CancellationToken` as its filter.
