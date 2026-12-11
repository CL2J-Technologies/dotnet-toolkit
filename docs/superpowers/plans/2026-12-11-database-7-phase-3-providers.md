# cl2j.Database 7.0, phase 3 (providers) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A provider for a related engine (MariaDB, Azure SQL, CockroachDB) is written by deriving one of ours and overriding only what differs, outside this repository, and registered like ours. Bulk insert streams the rows to the provider instead of copying them all into a `DataTable` first, and takes its timeout from its caller.

**Architecture:** The provider contract settles first (bulk write, key rules), then the three builders become public and derivable on that contract, then an assembly with no access to internals proves it by passing the shared MySQL suite with a derived builder. The bulk write receives one parameter object (`BulkWrite`) carrying a forward-only `DbDataReader` over the items, so the contract can grow without another break.

**Tech Stack:** .NET 10, xUnit v3, the shared integration suite on SQL Server, MySQL and PostgreSQL in containers, BenchmarkDotNet for the bulk insert check.

**Spec:** `docs/superpowers/specs/2026-12-10-database-7-design.md`, sections 6.6 (key read-back rules), 6.7 and 6.8 (phase 3 of section 8).

**Issues:** #161 and #207 (Task 1), #156 (Task 2), #154 (Tasks 3, 4 and 5).

## Global Constraints

- English everywhere. No application or customer name in code, comments, commits or PRs. No comparison with other libraries in public text.
- New beside old for what an **application** calls: every existing test stays green. The **provider contract** changes in this phase (spec 6.8 removes the `DataTable` contract), so three kinds of edit are allowed, each listed in the PR:
  1. regenerating `PublicApi/*.api.txt` (this phase removes lines: the `DataTable` `WriteBulkAsync`, `internal sealed` builders becoming public);
  2. adapting a test double that derives `RelationalCommandBuilder` to the new `WriteBulkAsync` signature (`TestProviderCommandBuilder`, `NumericFlagsCommandBuilder`); the double may load the reader into a `DataTable` (`DataTable.Load`) so the record it keeps and the assertions on it stay as they are;
  3. a test that calls a provider's bulk write with a `DataTable` passes `table.CreateDataReader()` instead.
  Changing or removing any other existing assertion is not allowed: stop and report to the orchestrator.
- `DataTableHelpers` (public) stays untouched until phase 6 removes it, with its tests. The value preparation it does (JSON text, type handler stored value, `DateTimeOffset` default) moves into one internal function that both it and the new reader call, so its existing tests keep covering the shared code.
- The `Type`-based statement methods stay until phase 6 (#165). Every one of them must route to its `TableDescriptor` overload, so a derived provider that overrides only the `TableDescriptor` overload is followed by both surfaces; a test proves it per statement.
- Every new asynchronous member takes a `CancellationToken`.
- Test first, red seen and reported; 100% of changed lines covered; coverage floors stay at 100%.
- Builds and tests in WSL; exit 134 "Internal CLR error" is not a verdict, check `Passed!` per project. Never disable Smart App Control. Use the Microsoft coverage collector.
- Performance notes (spec section 3): where two ways differ, the docs say so with what proves it. No figure that was not measured.
- One PR into `release/7.0.0` for the whole phase, `Refs #161, #207, #156, #154` in the PR body. The PR also lists every breaking change of the provider contract, for the phase 6 migration notes.

## Decisions taken for this phase (spec section 9 left them to the builder)

1. **The bulk write takes a parameter object.** `protected abstract Task WriteBulkAsync(BulkWrite write, CancellationToken cancellationToken)`, with `public sealed class BulkWrite` exposing `Connection`, `Transaction`, `Table`, `Columns`, `Rows` (a `DbDataReader`), `TimeoutSeconds`. Members can be added later without breaking a provider. `BulkWrite` has an internal constructor: only the core builds one.
2. **`Rows` returns stored values, already converted.** One reader column per entry of `Columns`, in the same order, named by `ColumnDescriptor.Name`. `GetFieldType` is the stored type (`string` for JSON). `GetValue` returns the value converted to that type, as `DataTable.Rows.Add` did (an `enum` becomes its stored integer; an `int` written to a `long` column becomes a `long`), or `DBNull`. A provider never sees a value of another type than the one the column reports.
3. **The timeout comes from the caller.** `TimeoutSeconds` is computed from the options of the operation's context (the database or session that runs it), not from `connection.GetDatabaseOptions()`. This closes #207. The old `ConnectionExtensions.BulkInsert` path passes the options it resolves today, so its behaviour does not change.
4. **Key rules are instance members of the builder (#156).** `protected virtual bool IsServerSuppliedType(Type storedType)` decides which single-key types default to `KeySource.Server` (today `int`, `long`, `Guid`); `public virtual bool HasIdentityReadBack(ColumnDescriptor column)` decides which server keys are read back after an insert (today: server, not `Guid`). Descriptor resolution, INSERT, bulk insert, identity write-back and DDL ask the builder. The static `CommandBuilderHelpers.IsSuppliedByTheServer` and `IsIdentity` keep their behaviour until phase 6 and are not called by the core any more. Descriptors are already cached per `(Type, formatter)`, so a derived builder gets its own.
5. **Public builders:** `public class SqlServerCommandBuilder`, `MySqlCommandBuilder`, `PostgreSqlCommandBuilder`, not sealed, with a public parameterless constructor and the existing `IIdentifierGenerator?` one. A member is part of the contract when a derived provider has a reason to change it; everything else stays private. MySQL's batch size becomes `protected virtual int InsertBatchRows => 1000`.
6. **Registration of a derived builder:** each `Add...Database` gains an overload `Add...Database<TBuilder>(name?, Action<DatabaseOptions> configure, Func<IServiceProvider, TBuilder> builder) where TBuilder : <Provider>CommandBuilder`. `AddDatabaseProvider` gains the `Func<IServiceProvider, ICommandBuilder>` form; the `Func<ICommandBuilder>` form stays and calls it.
7. **The proof assembly** (`cl2j.Database.Testing.DerivedMySql`, not packed) has no `InternalsVisibleTo` from any cl2j assembly and references only the packages a third party would. Its integration test project reuses the MySQL test classes by linking their files and supplies its own fixture, so no test is copied.

## Review Focus

1. Memory: a path that still materialises every row (a `ToList()` on the items, a `DataTable`, a reader that buffers).
2. Value conversion: a value whose runtime type differs from what `GetFieldType` reports (enum, widening numbers, `DateTimeOffset`, handler output); SqlBulkCopy and MySqlBulkCopy convert from what the reader returns.
3. Provider semantics kept: all or nothing (a failing row rolls back every row, with and without the caller's transaction), MySqlBulkCopy warnings refused, the row-count check, cancellation before and during the write, the "wrong connection type" `DatabaseException`.
4. A timeout still read from the connection on the new surface (#207).
5. Contract leaks: a protected or public member of a builder that needs an internal type; a key rule still decided statically somewhere.
6. The derived provider: anything it had to copy instead of override.

---

### Task 1: Streaming bulk insert with the caller's timeout (#161, #207)

**Files:**
- Create: `cl2j.Database/cl2j.Database/CommandBuilders/BulkWrite.cs`, `cl2j.Database/cl2j.Database/CommandBuilders/EntityDataReader.cs` (internal), the shared value-preparation function (internal, e.g. `Helpers/StoredValues.cs`)
- Modify: `RelationalCommandBuilder.cs` (`BulkInsertInto`, `WriteBulkAsync`), `Helpers/DataTableHelpers.cs` (calls the shared function, behaviour unchanged), `ConnectionExtensions.cs` / `DatabaseTable.cs` / `DatabaseSession.cs` (pass the context's options), the three provider builders
- Test: `cl2j.Database.Tests/EntityDataReaderTests.cs`, `cl2j.Database.Tests/BulkWriteTests.cs`; shared `BulkInsertStreamingTestsBase` plus three provider classes; the allowed double adaptations

**Steps:**
- [ ] Red, unit: the reader over an enumerable that counts what it yields; a recording provider that reads one row and checks that only one item was enumerated (today the whole sequence is consumed before `WriteBulkAsync` is called: see it fail).
- [ ] Red, unit: `GetFieldType`/`GetValue` per column kind: enum, `int` into `long`, nullable, JSON, type handler, `DateTimeOffset` null with and without a default, `byte[]`, `Guid`; `GetOrdinal` by name, `FieldCount`, `IsDBNull`, `Read` after the end.
- [ ] Red, shared suite on the three providers: a bulk insert through a `Use` session over a connection no database opened uses the session database's `BulkInsertTimeout` (a timeout of 1 second against a statement held by a lock, or the value observed through a recording builder if the server cannot show it; pick the one that is not fragile and say why in the PR). Today it uses the static options: see it fail (#207).
- [ ] Implement the reader, `BulkWrite`, and the three providers: `SqlBulkCopy.WriteToServerAsync(DbDataReader)`, `MySqlBulkCopy.WriteToServerAsync(DbDataReader)`, the MySQL batched `INSERT` walking the reader in `InsertBatchRows` chunks, PostgreSQL `COPY` walking the reader. Mappings stay by name.
- [ ] All existing bulk integration tests green on the three providers (all or nothing, warnings, cancellation, type handlers, JSON, string keys, composite keys, generators).
- [ ] Measure: the bulk insert benchmark in WSL at 10,000 and 100,000 rows with `MemoryDiagnoser`, before (release/7.0.0 at the phase start) and after. Allocated bytes per row must not grow with the row count; time no worse. Put the table in the PR. The 1,000,000-row run and the comparison with 6.7.0 are phase 7.
- [ ] Commit: `feat(database): bulk insert streams its rows to the provider and uses its caller's timeout`.

### Task 2: Overridable key rules (#156)

**Files:**
- Modify: `RelationalCommandBuilder.cs`, `Descriptors/TableDescriptorFactory.cs`, `CommandBuilders/CommandBuilderHelpers.cs` (the core stops calling the static rules), the code that writes the identity back after `Insert`
- Test: `cl2j.Database.Tests/KeyRuleOverrideTests.cs`

**Steps:**
- [ ] Red, unit, with a test builder that declares `long` caller-supplied and `string` server-supplied (or another pair that today's statics cannot express): the descriptor's `KeySource`, the DDL (no identity for the `long`, the server default for the other), the INSERT column list, the bulk insert columns and the identity read-back all follow the builder. Today they follow the statics: see it fail.
- [ ] Red, unit: with no override, everything is as today (existing tests already pin it; add one per rule if a branch is not covered).
- [ ] Implement; the statics stay public and unchanged in behaviour.
- [ ] Commit: `feat(database): providers can change which keys the server supplies`.

### Task 3: Public, derivable provider builders and their registration (#154)

**Files:**
- Modify: the three `*CommandBuilder.cs`, the three `*Extensions.cs`, `DatabaseExtensions.cs` (`AddDatabaseProvider`), `RelationalCommandBuilder.cs` (any member a provider needs that is internal today)
- Test: `cl2j.Database.Tests` (registration and routing), `PublicApi/*.api.txt`

**Steps:**
- [ ] Red, unit: for each `Type`-based statement method, a derived builder that overrides only the `TableDescriptor` overload is followed when the `Type` overload is called (any that is not: see it fail, then route it).
- [ ] Red, unit: `Add...Database<TBuilder>` registers the builder the factory returns, default and named; the factory receives the service provider; two named databases can each have their own builder type; table mappings, type handlers, type mappers and entity configurations reach the derived builder as they reach ours.
- [ ] Review every protected and public member of `RelationalCommandBuilder` and the three builders: list in the PR which ones are the contract and why, and which ones became private. No protected or public member may expose an internal type.
- [ ] Make the builders public; regenerate the API inventory (lines removed are listed in the PR).
- [ ] Commit: `feat(database): public provider builders that a provider can derive and register`.

### Task 4: The derived provider proof (#154)

**Files:**
- Create: `cl2j.Database/cl2j.Database.Testing.DerivedMySql/` (class library, `IsPackable=false`): `DerivedMySqlCommandBuilder : MySqlCommandBuilder` overriding at least one statement member, one type-mapping member and one key rule from Task 2, each with a reason a related engine would have (for example, the JSON column type as MariaDB declares it).
- Create: `cl2j.Database/cl2j.Database.DerivedMySql.IntegrationTests/`: links the MySQL integration test classes (`<Compile Include="..\cl2j.Database.MySql.IntegrationTests\**\*.cs" Exclude="...\MySqlFixture.cs;...obj/**" />`) and has its own fixture, same class name and namespace, registering the derived builder with `AddMySqlDatabase<DerivedMySqlCommandBuilder>`.
- Modify: `dotnet-toolkit.slnx`, the CI workflow if it lists test projects, the coverage settings if the new assembly must be excluded (it is test code).

**Steps:**
- [ ] The proof assembly builds with no `InternalsVisibleTo` granted to it, referencing `cl2j.Database` and `cl2j.Database.MySql` as a third party would. If something needed is internal, that is a Task 3 gap: fix it there.
- [ ] The whole shared MySQL suite passes with the derived builder. Any test that must differ because of an override is excluded by name in the project file, with the reason, and listed in the PR.
- [ ] One integration test of its own shows that each override took effect (the DDL it produced, the key it read back).
- [ ] Commit: `test(database): a provider outside the library derives the MySQL builder and passes the shared suite`.

### Task 5: Documentation (#154, #161, #156)

**Files:**
- Modify: `cl2j.Database/docs/providers/implementing-a-provider.md`, `cl2j.Database/docs/extending.md`, `cl2j.Database/docs/bulk-insert.md`, `cl2j.Database/docs/keys.md`, `cl2j.Database/README.md`

**Steps:**
- [ ] `implementing-a-provider.md`: deriving a builder (the contract members, what to override for a related engine), the `BulkWrite` contract (stored values, order, timeout, all or nothing), registering with `Add...Database<TBuilder>`. Every code example is the code of Task 4 or compiled and run in a test.
- [ ] `extending.md`: a section on derived providers and one on key rules, linking to the above. README: one line that a related engine can be supported by deriving.
- [ ] `bulk-insert.md`: rows are streamed; the performance note with the Task 1 measurement only (allocation per row, flat with the row count).
- [ ] `keys.md`: the key rules a provider can change.
- [ ] Commit: `docs(database): deriving a provider, streaming bulk insert, key rules`.

### Done when

- One PR into `release/7.0.0`, CI green, WSL full run green on every test project with every `cl2j.Database*` package at 100%.
- The PR lists: the reds seen, the allowed test edits, the API lines removed and added, the contract members and why, the Task 1 measurement, and the breaking changes for the phase 6 migration notes.
