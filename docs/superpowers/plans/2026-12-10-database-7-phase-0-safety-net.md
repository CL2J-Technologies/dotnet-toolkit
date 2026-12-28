# cl2j.Database 7.0, phase 0 (safety net) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Before any library change, pin the 6.7 public API and every database-reaching behaviour, so that each 7.0 change is either a reviewed API diff or a test that turns red.

**Architecture:** Three independent test-only deliverables, one pull request each into `release/7.0.0`: a public API inventory (unit test against checked-in lists), a member-to-integration-test map (attribute plus a unit test), and application characterisation tests (shared integration suite, run on SQL Server, MySQL and PostgreSQL). No library code changes.

**Tech Stack:** .NET 10, xUnit v3, the shared integration suite `cl2j.Database.IntegrationTests.Shared` bound per provider, Docker containers for the servers.

**Spec:** `docs/superpowers/specs/2026-12-10-database-7-design.md`, section 7.

## Global Constraints

- English everywhere: code, comments, test names, commits, PR text (CLAUDE.md).
- No application or customer name in code, comments, commits or PRs. Describe "an application" instead.
- Phase 0 changes no library code. If a test exposes a bug, keep the test characterising today's behaviour with a comment, open a `Bug` issue (parent #184, priority set), and list it in the PR. Do not fix it here.
- Every PR targets `release/7.0.0`, uses `Refs #n` (never Closes/Fixes/Resolves), and reports the red seen before the green.
- Coverage floors stay at 100% for every package (test-only changes must not lower them).
- Builds and tests run in WSL (Smart App Control blocks test DLLs on Windows; never disable it). A run that ends with exit 134 "Internal CLR error" is not a verdict: check that every test project printed `Passed!`.
- Integration tests must pass on all three providers.

## Review Focus

1. The inventory differs between Windows and Linux, or between two runs (member order, generic names, nullability context): sort ordinal, and normalise line endings before comparing.
2. An overloaded member is matched to the wrong test in the map (same name, different parameters): keys carry parameter types.
3. A shared test base used as evidence has no binding in one provider project, so the member is not tested there.
4. Provider differences in characterisation tests (identifier case on PostgreSQL, quoting, MySQL `JSON` and string comparison collation): use the existing `TestSql` helpers and the fixture, not hand-written provider SQL.
5. A characterisation test that passes for the wrong reason (asserts no exception only): every test asserts a value read back from the database.

---

### Task 1: Public API inventory (#185)

**Files:**
- Create: `cl2j.Database/cl2j.Database.Tests/PublicApi/PublicApiFormatter.cs`
- Create: `cl2j.Database/cl2j.Database.Tests/PublicApi/PublicApiInventoryTests.cs`
- Create: `cl2j.Database/cl2j.Database.Tests/PublicApi/PublicApiFormatterTests.cs`
- Create (generated, then reviewed): `cl2j.Database/cl2j.Database.Tests/PublicApi/cl2j.Database.api.txt`, `cl2j.Database.SqlServer.api.txt`, `cl2j.Database.MySql.api.txt`, `cl2j.Database.PostgreSql.api.txt`
- Modify: `CONTRIBUTING.md` (tests section: how to update the lists)

**Interfaces:**
- Produces: `static IReadOnlyList<string> PublicApiFormatter.Format(Assembly assembly)`; the four `.api.txt` files; the environment variable `CL2J_UPDATE_PUBLIC_API=1`.

Format decisions (one line per entry, sorted with `StringComparer.Ordinal`):
- Public types, nested public types included. Members that are public or protected (`Family`, `FamORAssem`). Internal, private and explicit interface implementations excluded; members marked `[CompilerGenerated]` excluded.
- Each line starts with the kind (`type`, `ctor`, `method`, `property`, `field`, `event`, `enum-value`), then modifiers (`public`/`protected`, `static`, `abstract`, `virtual`, `override`, `sealed`, `const`, `readonly`), then a C#-like signature with the full declaring type name, generic parameters and constraints, parameter names, `ref`/`out`/`in`/`params`/`this`, default values, and nullable reference annotations from `NullabilityInfoContext`.
- Types: kind (`class`, `struct`, `interface`, `enum`, `record`, `delegate`), base type, implemented interfaces sorted.
- Properties show their accessors (`{ get; set; }`, `init`), constants and enum values show their value.

- [ ] **Step 1: Write the formatter tests** in `PublicApiFormatterTests.cs` against private nested fixture types: a generic method with a `where T : class` constraint, a parameter `string? name = null`, a `protected virtual` method, an `enum` with explicit values, an `internal` member (absent from output), an explicit interface implementation (absent), a `record` (its compiler-generated members absent). Assert exact output lines.
- [ ] **Step 2: Write `Each_assembly_matches_its_checked_in_public_api(string assemblyName)`** as a `[Theory]` over the four assembly names. It reads `<assemblyName>.api.txt` next to the test source (locate the folder with `[CallerFilePath]`), compares with `Format`, line endings normalised to `\n`. On mismatch it fails with the lines prefixed `+ ` (new) and `- ` (gone), at most 200. With `CL2J_UPDATE_PUBLIC_API=1` it writes the file and passes.
- [ ] **Step 3: Run in WSL and see both fail** (formatter not written; lists missing).
- [ ] **Step 4: Implement `PublicApiFormatter`.** Run the formatter tests until green.
- [ ] **Step 5: Generate the lists** with `CL2J_UPDATE_PUBLIC_API=1`, then run again without it: green. Spot-check: the 42 `DbConnection` extension methods of `ConnectionExtensions` are listed, `KeyType` has its four values, no `internal` type appears. Run twice and on Windows build output too if possible, to confirm the output is identical (Review Focus 1).
- [ ] **Step 6: Document** in `CONTRIBUTING.md` (tests section): a public API change updates the lists with `CL2J_UPDATE_PUBLIC_API=1`, and the diff is reviewed in the PR.
- [ ] **Step 7: Commit and open the PR** into `release/7.0.0`, `Refs #185`, with the red of step 3 and the list sizes.

### Task 2: An integration test for every database member (#186)

**Files:**
- Create: `cl2j.Database/cl2j.Database.IntegrationTests.Shared/ExercisesAttribute.cs`
- Create: `cl2j.Database/cl2j.Database.Tests/IntegrationMapTests.cs`
- Modify: `cl2j.Database/cl2j.Database.Tests/cl2j.Database.Tests.csproj` (ProjectReference to the Shared project)
- Modify: existing `*TestsBase.cs` files in the Shared project (add `[Exercises]` only, no test changes)
- Create if gaps remain: `cl2j.Database.IntegrationTests.Shared/SurfaceGapTestsBase.cs`, and one `SurfaceGapTests.cs` binding in each of `cl2j.Database.IntegrationTests`, `cl2j.Database.MySql.IntegrationTests`, `cl2j.Database.PostgreSql.IntegrationTests` (mirror an existing binding such as `StringKeyInsertTests.cs`)

**Interfaces:**
- Produces: `[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)] public sealed class ExercisesAttribute(string member)`, where `member` is the key `"<DeclaringType.Name>.<Method.Name>(<ParameterType.Name>, ...)"` built from reflection names, for example `"ConnectionExtensions.Query(DbConnection, String, Object, DbTransaction, CancellationToken)"` (`T` for a generic parameter, `List`1` for a generic type, as `Type.Name` gives them).

Members in scope: public methods declared on `ConnectionExtensions`, `DatabaseTableExtensions`, `IDatabase` and `DatabaseTable<T>` whose return type is `Task`, `Task<>`, `ValueTask`, `ValueTask<>` or `IAsyncEnumerable<>`.

- [ ] **Step 1: Write `Every_database_member_has_a_shared_integration_test`**: it computes the keys of the members in scope and the keys found on `[Exercises]` in the Shared assembly, and fails listing every uncovered key, one per line, ready to paste.
- [ ] **Step 2: Write `Every_exercises_key_names_a_real_member`**: every attribute key matches a member in scope (catches typos now and renames in 7.0).
- [ ] **Step 3: Run in WSL and see step 1 fail** with the full list of keys. Keep the count for the PR.
- [ ] **Step 4: Annotate one existing test per member** in the Shared bases, choosing a test whose assertions read back what the member did. Only bases that have a binding in all three provider projects count (check with `grep -l "<Base>(" */*IntegrationTests/*.cs`; Review Focus 3).
- [ ] **Step 5: Write a gap test for each key still listed** in `SurfaceGapTestsBase`, named `<Member>_<observable result>`, asserting a value read back from the database (Review Focus 5). Bind it in the three provider projects.
- [ ] **Step 6: Run the whole Database test suite in WSL on the three providers:** green.
- [ ] **Step 7: Commit and open the PR** into `release/7.0.0`, `Refs #186`, with the red of step 3 (count of uncovered members), the number annotated, and the gap tests added.

### Task 3: Characterise what applications rely on (#187)

**Files:**
- Create: `cl2j.Database/cl2j.Database.IntegrationTests.Shared/ApplicationScenarioEntities.cs`
- Create: `cl2j.Database/cl2j.Database.IntegrationTests.Shared/ApplicationScenarioTestsBase.cs`
- Create: `ApplicationScenarioTests.cs` in each of `cl2j.Database.IntegrationTests`, `cl2j.Database.MySql.IntegrationTests`, `cl2j.Database.PostgreSql.IntegrationTests`

**Interfaces:**
- Consumes: `IDatabaseFixture` (`CreateDatabase`, `AddDatabase`, `OpenAsync`), the `TestSql` helpers.
- Produces: `ApplicationScenarioTestsBase`, whose class comment says these tests pin 6.7 behaviour that applications rely on, and that 7.0 must keep each one green or port it to the new surface.

The tests go through `IDatabase` (as applications do), except the transaction tests. Each creates and drops its own tables. Every test asserts values read back:

- [ ] **Step 1: Write the tests** (all in one base):
  - `Raw_sql_with_an_anonymous_object_binds_each_property_as_a_parameter`: insert three rows, two with `Status = "Open"`; `db.Query<T>(sql, new { Status = "Open" })` returns two; `db.QuerySingle<T>(sql, new { Id })` returns the row; `db.Execute(update, new { ... })` returns 1 and the change is read back.
  - `BuildSelectStatement_with_a_where_fragment_reads_every_mapped_column`: `db.BuildSelectStatement<T>("WHERE <key column> = @Id")` then `db.Query<T>(sql, new { Id })` returns the row with every mapped property equal to what was inserted.
  - `A_prefixed_generated_string_key_is_assigned_on_insert`: `[Column(Key = KeyType.AutoGeneratedKey, KeyPrefix = "ord_", Length = 36)]`; after `Insert`, the key starts with `ord_` and is at most 36 characters; a value set before `Insert` is replaced; `QuerySingle<T>(new { Id })` finds the row.
  - `A_natural_string_key_supplied_by_the_caller_is_inserted_as_set`.
  - `A_composite_key_of_string_and_int_is_inserted_and_found_by_example`.
  - `A_Json_column_round_trips_an_object_and_a_list`.
  - `An_Ignore_property_is_neither_written_nor_read`: the table has no such column, and the property reads back as its default.
  - `A_ForeignKey_column_round_trips`: parent and child tables created with `CreateTable`; the child row reads back with its reference.
  - `Update_and_DeleteKey_change_only_their_row`.
  - `Two_keyed_databases_on_one_server_resolve_separately_and_share_data`: `fixture.AddDatabase(services, "Write", ...)` and `"Read"` with the same connection string; `GetRequiredKeyedService<IDatabase>("Write")` inserts, `"Read"` finds the row, and the two instances differ.
  - `A_transaction_on_a_connection_rolls_back_execute_and_bulk_insert` and `A_transaction_on_a_connection_commits_execute_and_bulk_insert`: `db.CreateConnection()`, `BeginTransactionAsync`, `Execute` then `BulkInsert` with the transaction; after rollback nothing is read back, after commit both are.
- [ ] **Step 2: Bind the base** in the three provider projects.
- [ ] **Step 3: Run in WSL on the three providers.** These pin existing behaviour, so they are expected to pass at once; a failure is either a test mistake (fix the test) or a defect (Global Constraints: keep, issue, list). Then break each behaviour on purpose once (for example comment out the key generation, or the `Ignore` check, in a scratch change you do not commit) and record that the matching test turns red. This mutation check is the "red" reported in the PR.
- [ ] **Step 4: Commit and open the PR** into `release/7.0.0`, `Refs #187`, with the mutation results and any defects found.
