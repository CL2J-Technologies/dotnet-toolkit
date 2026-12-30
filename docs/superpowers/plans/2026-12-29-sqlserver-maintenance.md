# SQL Server Maintenance Package Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A package `cl2j.Database.SqlServer.Maintenance` that refreshes stale statistics and rebuilds half-empty indexes within a time budget, when the application calls it.

**Architecture:** Decisions are pure functions over facts read from the catalog. A store class holds all the SQL. The service runs a pass: rights, lock, list, decide, act, report.

**Tech Stack:** .NET 10, `cl2j.Database.SqlServer`, xunit v3, Testcontainers.

**Spec:** `docs/superpowers/specs/2026-12-29-sqlserver-maintenance-design.md`. Read it whole first. It is written from principles: do not look for, open or copy the maintenance code of any other repository.

## Global Constraints

- Everything in English. No application or customer name anywhere. `Refs #195`, never a closing keyword.
- Test first: each new test is seen failing for the right reason, and the pull request quotes it.
- Every added line covered. The new package has a floor of 100 in `.github/coverage/floors.json`.
- No `<Version>` in the project: the Database family file sets it.
- `cl2j.Database` and `cl2j.Database.SqlServer` are not changed. If something is missing there, say so in the pull request.
- Tests run in WSL: Smart App Control blocks test assemblies on Windows, and is never to be turned off.
- No bare `git stash`.

## Review Focus

- A database with no user table, or nothing due: a completed pass, no operation, no error.
- An index or a table dropped between the listing and its turn: reported as failed, and the pass goes on.
- A table with a computed, XML, spatial or full-text index, or a memory-optimized table: left alone, never an error at every pass.
- A read-only database (a replica): a clear error, not one failure per object.
- The application stopping during a rebuild: the statement is cancelled on the server and the lock is free for the next pass.

---

### Task 1: Project, options, registration

**Files:**
- Create: `cl2j.Database/cl2j.Database.SqlServer.Maintenance/` (`cl2j.Database.SqlServer.Maintenance.csproj`, `SqlServerMaintenanceOptions.cs`, `SqlServerMaintenanceExtensions.cs`, `ISqlServerMaintenance.cs`, `MaintenanceReport.cs`), `cl2j.Database/cl2j.Database.SqlServer.Maintenance.Tests/`
- Modify: `dotnet-toolkit.slnx`, `.github/coverage/floors.json`

**Interfaces — Produces:**

```csharp
public interface ISqlServerMaintenance
{
    Task<MaintenanceReport> UpdateStatistics(CancellationToken cancellationToken = default);
    Task<MaintenanceReport> RebuildIndexes(CancellationToken cancellationToken = default);
}

public sealed record MaintenanceReport(MaintenancePassStatus Status, IReadOnlyList<MaintenanceOperation> Operations, int Examined, TimeSpan Duration);
public enum MaintenancePassStatus { Completed, TimeBudgetReached, AlreadyRunning }
public sealed record MaintenanceOperation(MaintenanceTarget Target, string Schema, string Table, string? Name, double SizeMB, double? Measure, MaintenanceOutcome Outcome, TimeSpan Duration, Exception? Error);
public enum MaintenanceTarget { Table, Statistic, Index }
public enum MaintenanceOutcome { Done, WouldDo, TooLarge, LeftForNextPass, NotPermitted, Failed }
```

`Measure` is the percentage of modified rows for a statistic, and the fullness in percent for an index. The options and their defaults are the table of the spec, with `ConnectionString`.

- [ ] **Step 1: Failing tests.** `AddSqlServerMaintenance` in its four forms (`configure`, named, each with `IServiceProvider`), as `AddSqlServerDatabase` has them; a named one resolves by key; the defaults are the ones of the spec; the host does not start without a connection string, nor with: `TimeBudget` of zero or less, a percentage outside 1 to 100, `IndexMinFullnessPercent` at or above `IndexFillFactor`, a size, rate or count of zero or less, a negative `IndexLockWait`. Every reason is given at once. The message never holds the connection string.
- [ ] **Step 2: See them fail. Step 3: Implement. Step 4: See them pass. Commit.**

### Task 2: The decisions

**Files:**
- Create: `Facts.cs`, `StatisticsRules.cs`, `IndexRules.cs` in the package
- Test: `StatisticsRulesTests.cs`, `IndexRulesTests.cs`

**Interfaces — Produces** (all internal):

```csharp
record StatisticFacts(string Schema, string Table, string Name, long Rows, long Modifications, long Pages);
record IndexSize(string Schema, string Table, string Name, long Pages, int FillFactor);        // 0: none of its own
record IndexFacts(IndexSize Index, double FullnessPercent, double AverageRowBytes);

static class StatisticsRules
{
    static bool IsDue(StatisticFacts statistic, SqlServerMaintenanceOptions options);
    static bool UsesFullScan(StatisticFacts statistic, SqlServerMaintenanceOptions options);
    static IReadOnlyList<StatisticFacts> InOrder(IEnumerable<StatisticFacts> due);
}
static class IndexRules
{
    static double ReachableFullness(double averageRowBytes, int fillFactor);
    static bool IsDue(IndexFacts index, SqlServerMaintenanceOptions options);
    static bool IsTooLarge(IndexSize index, SqlServerMaintenanceOptions options);
    static TimeSpan Estimate(IndexSize index, SqlServerMaintenanceOptions options);             // size over rate, plus IndexLockWait
    static IReadOnlyList<IndexSize> MeasuringOrder(IReadOnlyList<IndexSize> indexes, DateOnly day);
    static IReadOnlyList<IndexFacts> RebuildOrder(IEnumerable<IndexFacts> due, SqlServerMaintenanceOptions options);
}
```

- [ ] **Step 1: Failing tests**, at each limit and one either side of it.
  - `ReachableFullness`: a page holds 8,096 bytes, and a row takes its size plus 2. Rows per page = the whole number that fits in `8096 * fillFactor / 100`, at least 1. Reachable = what those rows fill, in percent, at most the fill factor. Rows of 100 bytes at 90: between 89 and 90. Rows of 3,000 bytes at 90: about 74. Rows of 5,000 bytes: about 62.
  - The threshold is `IndexMinFullnessPercent * reachable / IndexFillFactor`, with the fill factor of the index when it has one: at 70, a freshly rebuilt index is never due.
  - `MeasuringOrder` is a shuffle whose seed is the day: the same day gives the same order, and over 30 days of a weekly pass each of 14 indexes is first at least once or, at least, in the first half.
  - A statistic with 0 rows and modifications is due by the count alone and divides by nothing.
- [ ] **Step 2: See them fail. Step 3: Implement. Step 4: See them pass. Commit.**

### Task 3: The SQL

**Files:**
- Create: `MaintenanceStore.cs` in the package, `cl2j.Database/cl2j.Database.SqlServer.Maintenance.IntegrationTests/` (fixture, `MaintenanceStoreTests.cs`, `RightsTests.cs`)

**Interfaces — Produces** (internal):

```csharp
sealed class MaintenanceStore(string connectionString, TimeSpan commandTimeout, ILogger logger)
{
    Task<IAsyncDisposable?> TryLock(CancellationToken cancellationToken);      // null: another pass runs
    Task<Rights> GetRights(CancellationToken cancellationToken);               // tables refused, sees every table, edition
    Task<IReadOnlyList<StatisticFacts>> GetStatistics(CancellationToken cancellationToken);
    Task<IReadOnlyList<IndexSize>> GetIndexes(long minPages, CancellationToken cancellationToken);
    Task<IndexFacts?> Measure(IndexSize index, CancellationToken cancellationToken);
    Task UpdateStatistic(StatisticFacts statistic, bool fullScan, CancellationToken cancellationToken);
    Task RebuildIndex(IndexSize index, int fillFactor, bool online, TimeSpan lockWait, CancellationToken cancellationToken);
}
```

- [ ] **Step 1: Failing tests** against a real server: each method on a small schema, with names that hold a `]`, a partitioned index, an index with its own fill factor, and every kind of index of the Review Focus.
- [ ] **Step 2: Implement.**
  - The database is a `SqlServerDatabase` on the connection string with `Command Timeout` set to the time budget plus one minute: the cancellation comes first.
  - The lock: `sp_getapplock`, exclusive, session owner, no wait, resource `cl2j.Database.SqlServer.Maintenance`, on a session kept open. It is released by `sp_releaseapplock` with a token that is not cancelled: a connection given back to the pool keeps its lock until it is reused.
  - `Measure` passes a database, an object and an index that are not null: a null one makes the server measure everything. It weighs the leaf level of the in-row data by pages, over all partitions.
  - Online: `ONLINE = ON (WAIT_AT_LOW_PRIORITY (MAX_DURATION = n MINUTES, ABORT_AFTER_WAIT = SELF))`, in whole minutes, at least one. Offline: `SET LOCK_TIMEOUT` before, in the same batch.
  - Editions with online rebuilds: `SERVERPROPERTY('EngineEdition')` 3, 5 and 8.
- [ ] **Step 3: `RightsTests`**, each with a login of its own: `db_ddladmin` with `VIEW DATABASE STATE` can do both operations; `ALTER` alone gives every table as refused, never an empty list; one table without rights is the only one refused; a login that cannot see every table is said to be so.
- [ ] **Step 4: See them pass. Commit.**

### Task 4: The passes

**Files:**
- Create: `SqlServerMaintenance.cs`, `MaintenancePass.cs` (deadline, operations, log) in the package
- Test: `StatisticsPassTests.cs`, `IndexPassTests.cs` (integration), `MaintenancePassTests.cs` (fake clock, fake store behind an internal interface)

- [ ] **Step 1: Failing tests, without a server.** Order of the calls; the rule of each outcome; nothing starts after the deadline; an operation cut at the deadline is `LeftForNextPass`, not `Failed`; a cancellation by the caller throws; one failure does not stop the pass; measuring stops at half of the budget; an estimate that does not fit is left and a smaller one after it still runs; one log line per operation, at the level the spec gives.
- [ ] **Step 2: Failing tests, against the server.** The table of the spec, "Tests and documentation", line by line, and one test per line of Review Focus. For "Nothing for nothing", run two passes and check that the second gives no `Done`. For "Readers first", hold a shared lock with a transaction, and check that another reader goes on while the rebuild waits.
- [ ] **Step 3: Implement.** The refusal of an edition without online rebuilds comes before the lock. An Express container (`MSSQL_PID=Express`) covers it, then `AllowOfflineRebuild`.
- [ ] **Step 4: See them pass, ten times for those that involve locks. Commit.**

### Task 5: Documentation, and the old tool

**Files:**
- Create: `cl2j.Database/docs/providers/sqlserver-maintenance.md`
- Modify: `README.md`, `CONTRIBUTING.md`, `cl2j.Database/README.md`, `cl2j.Database/docs/README.md`, `cl2j.Database/Directory.Build.props` (its comment lists the family)
- Delete: `Tools/cl2j.SqlServerMaintenancePlan/`, and its line in `dotnet-toolkit.slnx`

- [ ] **Step 1:** The page: what it does and does not do, the login and its rights as T-SQL ready to run, the options and how to adjust them from the report, what the outcomes mean, a full sample for a timer function and one for a background service (time zone and first run included), and `DryRun` first. The samples compile in a test, as the other pages do.
- [ ] **Step 2:** `dotnet pack` gives the package with its dependency on `cl2j.Database.SqlServer`. The whole suite passes with coverage; every floor at 100.
- [ ] **Step 3:** Commit, and open the pull request into `release/7.1.0`: the red runs, the list "rule of the spec, test that covers it", and that Azure SQL Database itself was not tested. Do not merge.
