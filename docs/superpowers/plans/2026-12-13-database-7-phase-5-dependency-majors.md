# cl2j.Database 7.0, phase 5 (dependency majors) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement your task of this plan. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** cl2j.Database 7.0 ships on the current major of each database driver: `Microsoft.Data.SqlClient` 8, `Npgsql` 11, `MySqlConnector` 3. Every default that changed and matters to a consumer is pinned by an integration test and documented.

**Architecture:** Three independent tasks, one provider package each, one PR each into `release/7.0.0`. They touch disjoint files and can run in parallel.

**Spec:** `docs/superpowers/specs/2026-12-10-database-7-design.md`, section 6.9 (phase 5 of section 8).

**Already done on `release/7.0.0`:** `Microsoft.Extensions.*` 11 (#103), the `cl2j.Smapper` removal (#105). The Dependabot major ignores of the three drivers are removed by the commit of this plan: `dependabot.yml` is read from `main`, so the change takes effect when 7.0 ships.

## Global Constraints

- English everywhere. No application or customer name in code, comments, commits or PRs. No comparison with other libraries in public text.
- Read the driver's own release notes and breaking-change list for every major between the current version and the target (the source is the driver's repository or documentation site). List each item in the PR with one of: *not affected* (and why), *pinned* (the test that pins it), *adapted* (the change made).
- An existing test assertion changes only when the driver's behaviour changed and the PR says so with the release-note item. Anything else: stop and report to the orchestrator.
- Every behaviour that changed and that a consumer would notice gets an integration test in the provider's suite (shared base when it applies to all providers, provider class otherwise), written first and seen failing on the old version when the old version can show the difference. When it cannot (a new default the old version did not have), say so in the PR.
- Do not change `<Version>` in `Directory.Build.props`: the release PR sets 7.0.0.
- Do not touch `Tools/` (its `Microsoft.Data.SqlClient` 5.2.3 reference is out of scope, spec 6.9).
- 0 warnings with the CI build settings; 100% of changed lines covered; coverage floors at 100%.
- Builds and tests in WSL; exit 134 "Internal CLR error" is not a verdict, check `Passed!` per project. Never disable Smart App Control. Use the Microsoft coverage collector.
- The PR lists every breaking change a consumer sees, for the phase 6 migration notes, and adds a migration note to the provider's README and `cl2j.Database/docs/providers/<provider>.md`: what changed and what to set to keep the old behaviour.

---

### Task A: `Microsoft.Data.SqlClient` 6.1.8 → 8.0.x (#104)

**Files:** `cl2j.Database/cl2j.Database.SqlServer/cl2j.Database.SqlServer.csproj`, its test projects, `cl2j.Database.SqlServer/README.md`, `cl2j.Database/docs/providers/sqlserver.md`, the SQL Server integration tests.

- [ ] Read the 7.0 and 8.0 release notes (both majors).
- [ ] Pin with tests: `MultiSubnetFailover` now on by default (what a connection string built by the library ends up with); waiting for a pooled connection counts against the connection timeout; `Encrypt` / `TrustServerCertificate` / authentication defaults against 6.x (#47 was caused by a changed default once).
- [ ] Check what the provider uses that moved or was removed: `SqlBulkCopy` (options, `UseInternalTransaction`, `WriteToServerAsync(DbDataReader)`), `SqlParameter` sizing, `SqlException` numbers the library maps, any package split (for example authentication providers moved to separate packages): a consumer that needs one must be told which.
- [ ] Update, build with 0 warnings, run the full SQL Server suite and the core suites.
- [ ] Commit: `feat(sqlserver)!: Microsoft.Data.SqlClient 8`.

### Task B: `Npgsql` 10.0.4 → 11.0.x (#137)

**Files:** `cl2j.Database/cl2j.Database.PostgreSql/cl2j.Database.PostgreSql.csproj`, its test projects, `cl2j.Database.PostgreSql/README.md`, `cl2j.Database/docs/providers/postgresql.md`, the PostgreSQL integration tests.

- [ ] Read the 11.0 release notes and breaking changes.
- [ ] Check that nothing uses multiplexing or large objects; check every type mapping the provider and its type mapper rely on (dates and `DateTimeOffset`, `timestamptz`, JSON, arrays, enums, `Guid`, numeric), `COPY` (binary import, as used by the bulk write), and the exception codes the library maps.
- [ ] Pin each changed behaviour with a test.
- [ ] Update, build with 0 warnings, run the full PostgreSQL suite and the core suites.
- [ ] Commit: `feat(postgresql)!: Npgsql 11`.

### Task C: `MySqlConnector` 2.6.2 → 3.0.x (#136)

**Files:** `cl2j.Database/cl2j.Database.MySql/cl2j.Database.MySql.csproj`, its test projects (the derived MySQL proof and its integration project included), `cl2j.Database.MySql/README.md`, `cl2j.Database/docs/providers/mysql.md`, the MySQL integration tests.

- [ ] Read the 3.0 release notes and breaking changes.
- [ ] Check how `Guid` is stored and read: `VARBINARY(16)` is no longer read as `Guid` under `GuidFormat=Binary16`. Pin what a `Guid` property and a `Guid` key do on the provider's default column type and under each `GuidFormat` the docs mention.
- [ ] Check `MySqlBulkCopy` (the `IEnumerable<DataRow>` overload the bulk write feeds, warnings, conflict option), the batched `INSERT`, connection-string defaults, and the exception codes the library maps.
- [ ] Pin each changed behaviour with a test; the derived MySQL proof suite must pass too.
- [ ] Update, build with 0 warnings, run the full MySQL suite, the derived MySQL suite and the core suites.
- [ ] Commit: `feat(mysql)!: MySqlConnector 3`.

### Finish (each task)

- [ ] WSL: every test project `Passed!`, CI-style build with 0 warnings, coverage floors at 100%.
- [ ] Open the PR into `release/7.0.0` with `Refs #<issue>`, the release-note checklist, the red runs seen, and the breaking changes for the migration notes. Move the issue to In Progress. Do not merge.
