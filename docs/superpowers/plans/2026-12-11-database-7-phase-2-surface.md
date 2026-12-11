# cl2j.Database 7.0, phase 2 (surface) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Everything an application does goes through the injected `IDatabase`: sessions with or without a transaction, a session over a connection another library opened, raw SQL on a session, parameterised interpolated SQL under its own entry, and ANSI string parameters for raw SQL. The 6.7 surface keeps working beside it.

**Architecture:** The operation logic stops finding its command builder from the connection. An internal operation context (connection, optional transaction, command builder, options, logger) is what the database, the session and the table view hand to the shared internals; the public `ConnectionExtensions` keep resolving a builder from the connection and then call the same internals. A session is that context plus ownership rules. `Sql(...)` is an interpolated-string handler that collects text and values; the database or session renders it with its own command builder. ANSI is a value wrapper bound as `DbType.AnsiString`.

**Tech Stack:** .NET 10, xUnit v3, the shared integration suite on SQL Server, MySQL and PostgreSQL in containers.

**Spec:** `docs/superpowers/specs/2026-12-10-database-7-design.md`, sections 6.1, 6.3 and 6.4 (phase 2 of section 8).

## Global Constraints

- English everywhere. No application or customer name in code, comments, commits or PRs.
- New beside old: every existing test stays green **without being edited**. Two kinds of edit are allowed, and the PR lists each one: adding a row to a list that enumerates the public surface (`IntegrationMapTests`' type scope, `BaseDatabaseTests.Operations`), and regenerating `PublicApi/*.api.txt`. Changing or removing an existing assertion is not allowed: stop and report to the orchestrator.
- The public API inventory is regenerated with `CL2J_UPDATE_PUBLIC_API=1` in each task that changes the API; in phase 2 the diff only adds lines.
- Every new public member that reaches the database gets an `[Exercises]` integration test in the shared suite, so it runs on all three providers.
- Every new asynchronous member takes a `CancellationToken` (last, defaulted).
- Test first, red seen and reported; 100% of changed lines covered; coverage floors stay at 100%.
- Builds and tests in WSL; exit 134 "Internal CLR error" is not a verdict, check `Passed!` per project. Never disable Smart App Control.
- Performance notes (spec section 3): where two ways of doing a thing differ in speed, the docs say so, with what proves it (a plan test, a benchmark). No figure that was not measured.
- One PR into `release/7.0.0` for the whole phase, `Refs #<task issue>` for each task in the PR body.

## Decisions taken for this phase (spec section 9 left them to the builder)

1. **New `IDatabase` members are default interface members** that throw `NotSupportedException` naming the implementing type; `BaseDatabase` implements them. Reason: test doubles and custom `IDatabase` implementations keep compiling, as `QueryStream` already does. Phase 6 revisits this when the old members go.
2. **One session type:** `public interface IDatabaseSession : IAsyncDisposable`, implemented by an internal sealed class. `Commit`/`Rollback` are valid only on a session from `BeginTransaction`; elsewhere they throw `InvalidOperationException`.
3. **`Use` does not attach the database to the connection.** The session carries its command builder; the connection-to-database table is not touched, so another holder of the same connection is not affected. This closes #201 for the new surface; the old `ConnectionExtensions` path keeps its fallback until phase 6 removes it.
4. **ANSI form:** a value wrapper, `public readonly record struct AnsiString(string? Value, int? Length = null)`, in namespace `cl2j.Database`. It works in an anonymous parameter object and as a `Sql(...)` hole. No global option that makes every string ANSI (it would lose non-ANSI text written to `nvarchar` columns).
5. **`Sql(...)` holes are always parameters.** A format specifier or an alignment on a hole is refused (`ArgumentException`): it would be ignored. A collection hole (other than `string` and `byte[]`) is refused in 7.0, with a message pointing to `Table<T>().QueryKeys`. No raw-text hole.
6. A session is not thread-safe: one operation at a time, documented.

## Review Focus

1. A session operation that silently reopens a closed connection, or runs outside the transaction it was given. Sessions never call `EnsureConnectionOpen`; every command of a session carries its transaction.
2. Any new-surface path that still reaches `CommandBuilderFactory.GetCommandBuilder(connection)` (the static fallback of #201). A test with two databases of the same provider and different `Entity<T>` configurations, used through `Use`, proves it does not.
3. Ownership: `OpenSession`/`BeginTransaction` sessions close their connection; dispose without `Commit` rolls back; a `Use` session never closes, commits or rolls back.
4. `Sql(...)`: text interpolated into SQL instead of a parameter, a parameter name that collides with user text, a provider whose placeholder differs.
5. ANSI: `AnsiString` sent as `nvarchar`, or a size that truncates.
6. Existing behaviour of `IDatabase` operations: unchanged, including their logging.

---

### Task 1: Operations take their command builder from their caller (#202)

Behaviour does not change; the command builder stops being looked up from the connection on the paths the database, the table view and (Task 2) the session use.

**Files:**
- Create: `cl2j.Database/cl2j.Database/Databases/OperationContext.cs` (internal)
- Modify: `cl2j.Database/cl2j.Database/ConnectionExtensions.cs`, `DatabaseTable.cs`, `Databases/BaseDatabase.cs`
- Test: `cl2j.Database/cl2j.Database.Tests/OperationContextTests.cs`; shared `CommandBuilderIsolationTestsBase` plus its three provider classes

**Interfaces:**
- Produces (internal): `sealed record OperationContext(DbConnection Connection, DbTransaction? Transaction, ICommandBuilder CommandBuilder, DatabaseOptions Options, ILogger Logger)`.
- Each `ConnectionExtensions` internal used by the table view and the database gets an overload taking `ICommandBuilder` (or the context); the public extension resolves the builder from the connection as today and calls it.
- `DatabaseTable<T>` built from a `BaseDatabase` that has a command builder uses that builder for every operation, including `Insert<TOut>`, `BuildSelectStatement` and `Select` (today they call `GetCommandBuilder(c)`).

**Steps:**
- [ ] Red: an integration test with two databases of the same provider registered in one container, each with a different `Entity<T>` column name for one type, where the second is registered last. `db1.Table<T>()` insert and read on the first must use the first database's column. Today `Insert<TOut>` and `BuildSelectStatement` reach the static registry: see it fail.
- [ ] Red: a unit test that a table view on a database with a builder never calls `CommandBuilderFactory.GetCommandBuilder` (a recording double, or a connection type no registered builder supports).
- [ ] Introduce `OperationContext` and the builder-taking internals; route `BaseDatabase` and `DatabaseTable<T>` through them.
- [ ] Green on all six Database test projects; no existing test edited.
- [ ] Commit: `refactor(database): operations take their command builder from their caller`.

### Task 2: Sessions, transactions and `Use` (#203)

**Files:**
- Create: `cl2j.Database/cl2j.Database/Databases/IDatabaseSession.cs`, `Databases/DatabaseSession.cs` (internal sealed)
- Modify: `Databases/IDatabase.cs`, `Databases/BaseDatabase.cs`, `DatabaseTable.cs`, `DatabaseTableExtensions.cs`
- Test: `cl2j.Database.Tests/DatabaseSessionTests.cs`; shared `SessionTestsBase` plus three provider classes; `IntegrationMapTests` type scope gains `IDatabaseSession`

**Interfaces:**
- `IDatabase`: `Task<IDatabaseSession> OpenSession(CancellationToken ct = default)`, `Task<IDatabaseSession> BeginTransaction(IsolationLevel isolationLevel = IsolationLevel.Unspecified, CancellationToken ct = default)`, `IDatabaseSession Use(DbConnection connection, DbTransaction? transaction = null)`.
- `IDatabaseSession`: `DbConnection Connection`, `DbTransaction? Transaction`, `DatabaseTable<T> Table<T>()`, `DatabaseTable<T> Table<T>(string name, string? schema = null)`, `Query<T>(string sql, object? param = null, CancellationToken)`, `QuerySingle<T>(...)`, `QueryStream<T>(...)`, `Execute(...)`, `Task Commit(CancellationToken)`, `Task Rollback(CancellationToken)`, `DisposeAsync()`.

**Behaviour:**
- `OpenSession` opens a pooled connection, no transaction; dispose closes it.
- `BeginTransaction` opens a connection and a transaction; `Commit` commits; dispose without `Commit` rolls back, then closes. A rollback failure during dispose is logged at `ExceptionLevel` and does not hide the close; dispose does not throw for it.
- After `Commit` or `Rollback`, the session has no transaction; a further operation fails with `InvalidOperationException` ("the transaction of this session is finished").
- `Use(connection, transaction)`: `ArgumentNullException` for a null connection; `ArgumentException` when the transaction's `Connection` is not that connection, or when the database's command builder does not support the connection's type. The session never opens, closes, commits or rolls back what it was given; `Commit`/`Rollback` throw `InvalidOperationException`; dispose does nothing to the connection.
- Before each operation of any session: the connection is `Open`, and a given transaction still has a `Connection`. Otherwise a `DatabaseException` saying which one ended. A provider that does not clear `Transaction.Connection` gets its own exception wrapped in `DatabaseException` on the next command; the test for each provider shows which case applies.
- Every operation of a session logs failures as the database does (`ExceptionLevel`), and `Query` traces as `IDatabase.Query` does.
- `session.Table<T>()` is bound to the session's connection, transaction and command builder, and applies the session's open/transaction check instead of `EnsureConnectionOpen`.

**Steps:**
- [ ] Red, shared suite, all three providers: commit persists; dispose without commit rolls back; explicit rollback; isolation level reaches the server (read it back where the provider exposes it); `Use` over a connection and transaction opened by the test, then the test commits and the row is there; `Use` leaves the connection open after dispose; a closed connection and a committed transaction behind a `Use` session give `DatabaseException`; `session.Table<T>()` operations run in the transaction (a second connection does not see the row before commit); raw SQL on a session with parameters; `QueryStream` on a session.
- [ ] Red, unit: argument errors of `Use`; `Commit` on an `OpenSession` or `Use` session; operations after `Commit`; the default interface members throw `NotSupportedException` naming the type; dispose swallows and logs a rollback failure (a failing transaction double).
- [ ] Implement; route session operations through Task 1's context.
- [ ] Regenerate the API inventory; add `IDatabaseSession` to the integration map scope; `[Exercises]` on each new member.
- [ ] Commit: `feat(database): sessions, transactions and Use over another library's connection`.

### Task 3: `Sql(...)`, parameterised interpolated SQL (#204)

**Files:**
- Create: `cl2j.Database/cl2j.Database/Sql/SqlInterpolatedStringHandler.cs`, `Sql/SqlCommand.cs` (names may change; the inventory makes them reviewed)
- Modify: `Databases/IDatabase.cs`, `Databases/BaseDatabase.cs`, `Databases/IDatabaseSession.cs`, `Databases/DatabaseSession.cs`
- Test: `cl2j.Database.Tests/SqlInterpolationTests.cs`; shared `InterpolatedSqlTestsBase` plus three provider classes

**Interfaces:**
- `IDatabase.Sql(ref SqlInterpolatedStringHandler sql)` and `IDatabaseSession.Sql(...)` return a command object with `Query<T>(CancellationToken)`, `QuerySingle<T>(CancellationToken)`, `QueryStream<T>(CancellationToken)`, `Execute(CancellationToken)`.
- The handler keeps literal segments and values. Rendering happens at execution with the database's or session's command builder: each value becomes a parameter named by the builder's parameter convention (`@p0`, `@p1`, ... where the provider takes `@`), never text. `null` binds `DBNull`. An `AnsiString` value binds as Task 4 says.
- The text of the command (with placeholders) is what the trace log shows; parameter values are not logged.

**Steps:**
- [ ] Red, unit: the rendered text and parameters for literals only, one hole, several holes, a hole of each supported type, `null`, a string containing a quote and `{`/`}`; a format specifier or alignment → `ArgumentException`; a collection hole → `ArgumentException` naming `Table<T>().QueryKeys`; the same interpolated text passed to `Query<T>(string)` still binds to the `string` overload (compile-time test: the existing overload is chosen, nothing silently changes).
- [ ] Red, shared suite: an injection attempt in a hole (`' OR 1=1 --`) is a value, not SQL; query, single, stream and execute work on all three providers, on the database and on a session in a transaction.
- [ ] Implement; regenerate the inventory; `[Exercises]` on the command members (add the command type to the map scope).
- [ ] Commit: `feat(database): Sql(...) runs interpolated SQL with every value as a parameter`.

### Task 4: ANSI string parameters for raw SQL (#205)

**Files:**
- Create: `cl2j.Database/cl2j.Database/AnsiString.cs`
- Modify: `Helpers/ParameterDeclaration.cs`, `ConnectionExtensions.cs` (the `Bind` path), and Task 3's renderer
- Test: `cl2j.Database.Tests/AnsiStringTests.cs`; SQL Server `ParameterTypingPlanTests` (new test methods only); shared `AnsiParameterTestsBase` plus three provider classes

**Interfaces:**
- `public readonly record struct AnsiString(string? Value, int? Length = null)` with an implicit conversion from `string`? **No**: an implicit conversion would make a plain string ANSI by accident. Construction is explicit.
- An `AnsiString` property of an anonymous parameter object, or an `AnsiString` hole in `Sql(...)`, binds `DbType.AnsiString`, value `Value` (`DBNull` for null), `Size` = `Length` when given, else today's ANSI size rule (8000, `-1` beyond).

**Steps:**
- [ ] Red, SQL Server plan test: a `varchar` indexed column queried with `new { Code = new AnsiString(code) }` gives an index seek; the same query with a plain string gives the implicit-conversion scan (the plan test that exists for keys is the model).
- [ ] Red, shared suite: an `AnsiString` parameter round-trips on all three providers (PostgreSQL and MySQL treat it as text); null; a `Length` shorter than the value is refused with `ArgumentException` rather than truncating silently.
- [ ] Implement; regenerate the inventory.
- [ ] Commit: `feat(database): AnsiString sends a raw-SQL string parameter as varchar`.

### Task 5: Documentation and performance notes (#206)

**Files:**
- Create: `cl2j.Database/docs/sessions.md`
- Modify: `cl2j.Database/docs/queries.md` (raw SQL, `Sql(...)`, `AnsiString`), `cl2j.Database/README.md` (the documentation table), `docs/insert-update-delete.md` if it shows transactions

**Content:**
- Sessions: the three ways to get one, ownership, what happens when another library closes the connection or ends the transaction, one operation at a time, handing `Connection`/`Transaction` to another library, and `Use` the other way.
- `Sql(...)` vs `Query<T>(string, object)`: when to use which; holes are values, never text; why there is no raw-text hole.
- Performance notes: one session for several operations reuses one connection instead of one pooled open per call; an `AnsiString` parameter keeps an index seek on a `varchar` column where a plain string scans (proved by the plan test). No unmeasured figures.
- Every page says which tests prove each statement, as the other pages do.

**Steps:**
- [ ] Write; check every code sample compiles (a doc-sample test or copying them into a test).
- [ ] Commit: `docs(database): sessions, interpolated SQL and ANSI parameters`.
