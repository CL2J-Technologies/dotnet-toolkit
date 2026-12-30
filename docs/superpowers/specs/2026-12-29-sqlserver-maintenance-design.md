# SQL Server maintenance package (#195)

Target: `cl2j.Database.SqlServer.Maintenance` 7.1.0, a new package of the Database family. Size: a project.

## Intent

The applications that use the library run on Azure SQL Database, which has no agent to schedule maintenance. Keys made of random values leave index pages partly empty, and statistics go stale. Each application should get safe maintenance from a package, called from the background work it already has.

## Goals

- Refresh the statistics that need it, and rebuild the indexes that need it, within a time limit.
- Readers and writers of the application go first.
- What was done, skipped or failed is in a report and in the log. A right that is missing is never read as "nothing to do".
- Every rule of this document has a test.

## Non-goals

- Scheduling. The application calls the package.
- Several databases in one pass. Each is registered and called on its own.
- Resumable rebuilds: a paused one keeps its space and its state between passes. A possible later addition for large indexes.
- Reorganizing, defragmenting heaps, columnstore indexes, backups, integrity checks, other servers.

## Approaches

| Approach | Trade-off |
| --- | --- |
| **A. A service the application calls** (chosen) | About fifteen lines to write per application. Works with a timer function as well as with a background service. |
| B. The same with a scheduler inside | Quicker to plug in, but time zones, restarts and missed runs become the package's, and it does not suit a host with its own timer. It can be added later without a break. |

It is written from principles. No code is copied from another repository.

## The API

```csharp
services.AddSqlServerMaintenance(o => o.ConnectionString = "...");

public interface ISqlServerMaintenance
{
    Task<MaintenanceReport> UpdateStatistics(CancellationToken cancellationToken = default);
    Task<MaintenanceReport> RebuildIndexes(CancellationToken cancellationToken = default);
}
```

- Registration follows `AddSqlServerDatabase`: a named form for several databases, a form given the `IServiceProvider`, and options validated when the host starts.
- The connection string is the package's own, never the application's. Maintenance needs rights the application should not have, see below.

### Rights

The documentation recommends a login of its own, in the role `db_ddladmin` and with `VIEW DATABASE STATE`. It sees every table, new ones included, and cannot read their rows.

`ALTER` on the tables is not enough. Checked on SQL Server 2022: the login can refresh a statistic and rebuild an index, but `sys.dm_db_stats_properties` gives it empty values and no error, so nothing would ever look stale. It also needs `SELECT`, and it does not see the tables it was given nothing on.

So a pass starts by checking the rights of the login:
- a table it sees without the rights needed is in the report as not permitted, with a warning in the log;
- a login that may not see every table (neither the role, nor the owner, nor `VIEW DEFINITION`), or that has the rights on none, throws.

### Options

| Option | Default | Meaning |
| --- | ---: | --- |
| `TimeBudget` | 25 min | The pass ends by then |
| `DryRun` | `false` | Measure and report, change nothing |
| `StatisticsMinModifications` | 1,000 | Both must be reached to refresh |
| `StatisticsMinModifiedPercent` | 1 | |
| `StatisticsFullScanMaxSizeMB` | 128 | Full scan up to this size, the server's sample beyond |
| `IndexMinPages` | 1,000 | Smaller indexes are ignored |
| `IndexMinFullnessPercent` | 75 | Rebuild below |
| `IndexFillFactor` | 90 | For an index that has none of its own |
| `IndexMaxSizeMB` | 1,024 | Larger ones are reported, not rebuilt |
| `IndexRebuildMBPerMinute` | 60 | Used to estimate whether a rebuild fits |
| `IndexLockWait` | 5 min | How long a rebuild waits for its lock before it gives up |
| `AllowOfflineRebuild` | `false` | See below |

The defaults come from one application's measurements on a small Azure SQL tier. The documentation says to adjust them from the durations in the report. Validation refuses values that contradict each other, such as a fullness threshold at or above the fill factor.

### The report

The pass (completed, stopped by the time budget, or not run because another one was running) and one entry per statistic or index acted on, due or failed: schema, table, name, size, the measure that decided, the outcome, the duration and the error. An object that needed nothing is only counted.

Each operation writes one log line as it ends: information when done, warning when left out, error when failed.

## Rules

**Statistics.** Those of user tables, modified past both thresholds, the most modified relative to their size first. Not `sp_updatestats`, which refreshes anything modified once.

**Indexes.** Rowstore, clustered and nonclustered, of user tables, neither disabled nor hypothetical.

1. The size comes from the catalog. The fullness of the pages is then measured by sampling, over all partitions.
2. The criterion is fullness, not fragmentation: a half-empty page is still read whole, while the order of pages matters little on SSD.
3. An index created with a fill factor of its own keeps it: someone chose it. Its threshold is lowered in proportion.
4. With very wide rows, a rebuild cannot fill the pages to the fill factor. The threshold is lowered for them, or the same index would be rebuilt at every pass for nothing.
5. The emptiest first, against what a rebuild can reach.
6. A rebuild that would not fit in the time left, one wait for the lock included, is not started: cancelled, all its work is lost.
7. Measuring takes at most half of the budget. When it cannot measure everything, the next pass must not always leave out the same indexes.

**The rebuild** is online, and waits for its lock at low priority: after `IndexLockWait` it gives up, and the application's queries go on. An index that cannot be rebuilt online is reported as failed; it is never rebuilt offline on an edition that can do it online.

**The time budget is a deadline.** Nothing starts after it, and a statement still running is cancelled on the server and reported as left for the next pass.

**An edition without online rebuilds** (Standard, Express). `RebuildIndexes` throws `NotSupportedException` before any work, naming `AllowOfflineRebuild`. With the option, it rebuilds offline, which blocks the table while it runs, and also while it waits for its lock, `IndexLockWait` at most: the documentation warns about it. `DryRun` and `UpdateStatistics` work on every edition.

**One pass at a time.** A pass takes an application lock in the database (`sp_getapplock`) and holds it to the end. When it is taken, the call returns at once and the report says so. Both operations share the lock.

**Errors.** An operation that fails is reported and the pass goes on. A database that cannot be reached throws. A cancellation by the caller throws; the end of the budget does not.

**Names** are always quoted, a `]` included.

## Structure

- It depends on `cl2j.Database.SqlServer` and runs its SQL through an `IDatabase` of its own.
- The default command timeout of 30 seconds would stop a rebuild: the timeout is set from the budget on the package's own connection.
- Decisions (what is due, in what order, what fits) are apart from the SQL, and tested without a server. Time comes from `TimeProvider`.

## Tests and documentation

Test first, every added line covered. **Every rule above has at least one test, and the pull request lists them, rule by rule.** A rule that cannot be tested is listed there with the reason.

Against a real SQL Server:

| Rule | Test |
| --- | --- |
| Statistics | A stale one is refreshed and its counter is back to 0; one under either threshold is not; full scan or sample by size |
| Indexes | A half-empty one is rebuilt and fuller after; small, large, disabled, heap and columnstore ones are left; partitions |
| Nothing for nothing | A second pass on wide rows, and on an index with its own fill factor, rebuilds nothing |
| Readers first | A rebuild behind a long read gives up, and other queries go on |
| `DryRun` | The report is full, and the database unchanged |
| Rights | The role; `ALTER` alone; one table without rights; a login that does not see every table |
| One pass at a time | Two at once: one works, the other says so; the lock is free after a failure and after a cancellation |
| Budget | A statement cut at the deadline, and the rest left for the next pass |
| Errors | One failure does not stop the pass; an unreachable database throws; a cancellation throws |
| Names | A `]` in a schema, a table and an index |
| Edition | An Express container: refused, then allowed offline |

Without a server, with a fake clock: every decision (thresholds, order, what fits, the measuring half, the change of order between passes), the validation of the options, the registrations, the report and the log lines.

Azure SQL Database itself has no container: what differs there is not covered by the automatic tests. The pull request says so, and the owner runs a `DryRun` pass on a real one before the release.

- A documentation page: permissions, options, the report, and full samples for a timer function and a background service.
- `Tools/cl2j.SqlServerMaintenancePlan` is removed.
- The package joins the lists of packages (`README.md`, `CONTRIBUTING.md`, the Database documentation).

## Left to the builder

Type and option names beyond those above, how the wide-row threshold is computed, how the order of measuring changes between passes, and the texts of the messages.
