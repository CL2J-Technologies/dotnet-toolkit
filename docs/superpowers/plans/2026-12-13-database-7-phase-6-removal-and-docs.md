# cl2j.Database 7.0, phase 6 (removal, migration notes, docs) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The 7.0 public API is the one the spec describes and nothing else: one entry point (`IDatabase`), table operations only through `Table<T>()`, no process-wide state, no 6.x key kinds. Every removal has a migration note, and the docs describe only the 7.0 surface, with the performance notes of spec section 3.

**Architecture:** Phases 1 to 5 added the new surface beside the old one. This phase deletes the old public wrappers, not logic (spec 6.1: the logic already lives in internal code shared by the database, the session and the table view). Then it writes the migration guide from the breaking changes each phase recorded in its PR, and rewrites the docs on the 7.0 surface.

**Spec:** `docs/superpowers/specs/2026-12-10-database-7-design.md`, sections 3, 5 (Migration), 6.1, 6.2, 6.6, 6.7, 6.8 and 7 (phase 6 of section 8).

**Issues:** #165 (removal), #201 (the static fallback registry it describes disappears with `CommandBuilderFactory`).

## Global Constraints

- English everywhere. No application or customer name in code, comments, commits, PRs or docs. No comparison with other libraries in public text.
- **7.0 breaks cleanly:** no `[Obsolete]` shim, no forwarding member, migration notes instead (spec section 5).
- **Only the tests of removed members are deleted, and only after their behaviour has a test on the new surface** (spec section 7). For each test class or method you delete, the PR names the new-surface test that pins the same behaviour on the same providers. Where none exists, port the test to the new surface first (seen passing), then delete the old one. Use `cl2j.Database.Tests/IntegrationMapTests.cs` (the phase 0 member-to-test map) and the public API inventory. If a behaviour pinned by an old test cannot be expressed on the new surface, stop and report to the orchestrator: that would be a loss the spec does not allow.
- **No silent rebinding** (spec anti-goal): after a member is removed, a call written against it must fail to compile, never bind to a remaining overload with another meaning. For each removed overload of `Query`, `QuerySingle`, `QueryStream`, `Execute`, `Insert`, `Update`, check what a call with the same arguments binds to now, and list the result in the PR. A call that would still compile against a different member is a blocker: stop and report.
- Changes to existing assertions are limited to: deleting tests of removed members (rule above), moving a test from the old surface to the new one with the same assertions, regenerating `PublicApi/*.api.txt` (this phase removes lines), and renaming `ColumnAtribute` to `ColumnAttribute` where tests read it. Anything else: stop and report.
- Coverage floors stay at 100% on every package. A line that becomes unreachable once its public caller is removed is deleted, not covered by a contrived test.
- 0 warnings with the CI build settings. Builds and tests in WSL: exit 134 "Internal CLR error" is not a verdict, so check `Passed!` per project. Never disable Smart App Control. Use the Microsoft coverage collector.
- Performance notes cite measured figures only: the published 6.7.0 benchmark tables, or a number measured in this phase with the command given. Phase 7 refreshes them against the 7.0 code.
- One PR into `release/7.0.0`, with one commit per task, and `Refs #165, #201` in the body.

## What is removed (spec 6.1, 6.2, 6.6, 6.7, 6.8, #165)

1. Every operation extension on `DbConnection` in `ConnectionExtensions`: about 46 public members today; check the inventory. `ToJsonString<T>`, if still public, is judged with item 9.
2. The static registration and options: `SqlServer.Register()`, `MySql.Register()`, `PostgreSql.Register()`, `UseDatabase(...)` (both overloads), `ConnectionExtensions.Logger`, `ConnectionExtensions.DatabaseOptions`, and the provider constructors that exist only for the static path (the three-argument ones #165 names, if still present).
3. `CommandBuilderFactory` (public type, its `Register` and `GetCommandBuilder`), and the hidden connection-to-database table. After this, nothing in the library is process-wide. Close the path #201 describes: a test that no operation can reach a builder from a static registry. If the type is simply gone, the PR states that the path no longer exists.
4. `IDatabase.CreateConnection()`. A connection for another library comes from a session.
5. The entity members of `IDatabase`: `Insert<T>`, `Update<T>`, `Update<T, TValue>`, `DeleteKey<T>`, `Query<T>()`, `Query<T>(filter)`, `QuerySingle<T>(filter)`, `QueryStream<T>()` (the entity form), `QueryKeys<T>`, `Exists<T>`, `NewKey<T>`, `BuildSelectStatement<T>`. Kept on `IDatabase`: the `string` raw-SQL forms of `Query`, `QuerySingle`, `QueryStream` and `Execute`, plus `Sql`, `OpenSession`, `BeginTransaction` and `Use`. Keep the same split on `IDatabaseSession` if it carries entity members.
6. The `Type`-based statement methods of `ICommandBuilder` / `RelationalCommandBuilder` that duplicate a `TableDescriptor` overload (#165). Phase 3 routed every one of them to its descriptor overload.
7. The 6.x key kinds: `KeyType` (with `None`, `Key`, `AutoGeneratedKey`, `SelfGeneratedKey`), `ColumnAttribute.Key` and `ColumnAttribute.KeyPrefix`, and the `IIdentifierGenerator` path that serves them, if nothing in 7.0 uses it. The 7.0 replacements: "is a key" and `KeySource` / `KeyGenerator`, the prefixed-string generator for `AutoGeneratedKey` + `KeyPrefix`, `KeySource.Caller` with `NewKey` for `SelfGeneratedKey`. Whatever form "is a key" takes on `[Column]` after the removal, it is listed in the PR for review. `IDatabaseFormatter.GetColumnKeyType` and `RelationalCommandBuilder.GetColumnKeyType` go too if they exist only for `KeyType`.
8. `DataTableHelpers` (public). Its value preparation already lives in the internal `StoredValues`. Also the static `CommandBuilderHelpers.IsSuppliedByTheServer` and `IsIdentity`; phase 3 replaced them with builder members.
9. `ColumnDescriptor.ColumnAtribute` is renamed `ColumnAttribute` (#165), with no shim.
10. **For review, not removal:** list in the PR every public type or member that remains, has no use for an application or a provider author, and looks like an implementation detail. Candidates: `DescriptorsHelpers.GetTableMetaData`, `GetTableProperties`, `GetColumnName`, `GetKeys`; `TableDescriptorFactory.Create`; `ConnectionExtensions.ToJsonString`; `DbReaderValues` members other than those the generated code calls. Give each one a one-line reason to keep it or to make it internal. Make none of them internal without the orchestrator's answer.

## Review Focus

1. A behaviour lost with a deleted test (constraint 2): the PR's deleted-test → new-test table is complete and every entry is real.
2. Silent rebinding (constraint 3).
3. Leftover process-wide state: a `static` field holding a builder, options, a logger or a connection map.
4. The docs: an example that uses a removed member, or one that is not compiled by a `DocumentationSamplesTests` test.
5. The migration guide: a breaking change recorded in a phase PR (#200, #210, #213, #215, #216, #217, #219, #221) that the guide omits.

---

### Task 1: Remove the `DbConnection` surface and the process-wide state (items 1 to 4)

- [ ] Build the deleted-test → new-test table for every test of items 1 to 4. Port the missing ones first.
- [ ] Remove items 1 to 4, and the internal code that only they reached.
- [ ] The test for #201 (item 3).
- [ ] Regenerate the API inventories; the diff only removes lines, apart from renames listed in the PR.
- [ ] Commit: `feat(database)!: remove the DbConnection operations and the static registration`.

### Task 2: Remove the duplicate entity operations and the 6.x key model (items 5 to 9)

- [ ] The table and the porting, as in Task 1.
- [ ] Remove items 5 to 9; the silent-rebinding check (constraint 3).
- [ ] Regenerate the API inventories.
- [ ] Commit: `feat(database)!: remove the duplicate entity operations and the 6.x key kinds`.

### Task 3: Migration guide

- [ ] Gather the breaking changes from the bodies of the phase PRs listed in review focus 5, and from tasks 1 and 2.
- [ ] Write `cl2j.Database/docs/migrating-to-7.md`, organised by what an application does:
  - wiring: from `AddDatabase` / `Register` / `UseDatabase` to `Add...Database`, with named databases and read replicas;
  - entity calls: `db.Insert(x)` becomes `db.Table<T>().Insert(x)`, with a table of every removed member and its replacement;
  - keys: `KeyType` to `KeySource` / generators;
  - connections: `CreateConnection` and `ConnectionExtensions` to sessions and `Use`;
  - raw SQL: unchanged, plus `Sql(...)` and `AnsiString`;
  - bulk insert: the semantics phase 3 changed;
  - providers: the driver majors, with a link to each provider page.
  Each entry says what to change, with a before/after snippet.
- [ ] The before/after snippets that use 7.0 are compiled by a `DocumentationSamplesTests` test.
- [ ] A migration section in `cl2j.Database/README.md` and in each provider README, linking to the guide. Create `cl2j.Database.PostgreSql/README.md` like the SQL Server and MySQL ones (phase 5), so the three provider packages show their own page on nuget.org.
- [ ] Commit: `docs(database): migration guide to 7.0`.

### Task 4: Docs on the 7.0 surface, with performance notes

- [ ] Rewrite every page of `cl2j.Database/docs/`, `cl2j.Database/README.md` and `docs/extending.md` (where it covers the Database family) so that no example and no sentence uses a removed member. `grep` for each removed name and list the results, which must be empty outside the migration guide.
- [ ] Performance notes (spec section 3), each with its measured figure and its source:
  - the run-time reader for a type configured in code or changed by a convention;
  - `Query` against `QueryStream` for large results;
  - `BulkInsert` against `Insert` in a loop;
  - any case found on the way.
- [ ] Every example is compiled and run by a `DocumentationSamplesTests` test.
- [ ] Commit: `docs(database): the 7.0 surface and its performance notes`.

### Finish

- [ ] WSL: every test project `Passed!`, CI-style build with 0 warnings, coverage floors at 100%. Report the test counts per project before and after the phase, beside the deleted and ported tests.
- [ ] Open the PR into `release/7.0.0` with:
  - `Refs #165, #201`;
  - the deleted-test → new-test table;
  - the rebinding check;
  - the item 10 list;
  - the API inventory diff summary;
  - the grep result of Task 4.

  Move #165 and #201 to In Progress. Do not merge.
