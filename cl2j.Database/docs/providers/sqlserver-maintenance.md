# SQL Server maintenance

Package `cl2j.Database.SqlServer.Maintenance` refreshes the statistics that need it and rebuilds the half-empty
indexes, within a time budget. It is for a database with no agent to schedule that work, such as Azure SQL
Database. It runs nothing by itself: the application calls it, from a timer or a background service. The package
is new in 7.1.

## What it does, and does not

| | |
|---|---|
| Statistics | Those of user tables modified past both thresholds, the most modified relative to their size first. A statistic keeps its `NORECOMPUTE` setting. A statistic the server has never built is left alone. |
| Indexes | Rowstore, clustered and nonclustered, of user tables, neither disabled nor hypothetical, all partitions. An index is rebuilt when its pages are half empty, whatever its fragmentation. |
| Readers and writers | A rebuild is online and waits for its lock at low priority: after `IndexLockWait` it gives up, and the queries of the application go on. |
| Time | Nothing starts after `TimeBudget`, and a statement still running is cancelled on the server. A rebuild that would not fit in the time left is not started. |
| One pass at a time | A pass holds an application lock of the database: another one, from any instance, returns at once with `AlreadyRunning`. |
| Not done | Reorganizing, heaps, columnstore indexes, full-text indexes, memory-optimized tables, backups, integrity checks, several databases in one pass. |

## Register

<!-- compiled: MaintenanceRegistration1 -->
```cs
services.AddSqlServerMaintenance(o => o.ConnectionString = maintenanceConnectionString);
services.AddSqlServerMaintenance("reporting", o => o.ConnectionString = reportingConnectionString);   // one more database
```

`ISqlServerMaintenance` has two operations, `UpdateStatistics` and `RebuildIndexes`. A named maintenance is
resolved with `[FromKeyedServices("reporting")]`. A form of each registration takes the `IServiceProvider` first, for
a connection string that comes from the configuration. The options are validated when the host starts.

## The login

Give the maintenance a login of its own: it needs rights the application should not have. It takes the role
`db_ddladmin` and the permission `VIEW DATABASE STATE`. It then sees every table, new ones included, and cannot read
their rows.

On Azure SQL Database, run in the database itself:

```sql
CREATE USER maintenance WITH PASSWORD = '<a long random password>';
ALTER ROLE db_ddladmin ADD MEMBER maintenance;
GRANT VIEW DATABASE STATE TO maintenance;
```

On SQL Server, run the first statement in `master` and the rest in the database:

```sql
CREATE LOGIN maintenance WITH PASSWORD = '<a long random password>';
```

```sql
CREATE USER maintenance FOR LOGIN maintenance;
ALTER ROLE db_ddladmin ADD MEMBER maintenance;
GRANT VIEW DATABASE STATE TO maintenance;
```

`db_ddladmin` can change the schema, dropping tables included: keep the password as safe as that deserves.

`ALTER` on the tables is not enough. With it alone, SQL Server answers the question "how many rows were modified"
with nothing and no error, so nothing would ever look stale; and the login does not see the tables it was given
nothing on. A pass therefore checks the rights first:

- a table the login sees but cannot maintain is in the report as `NotPermitted`, with a warning;
- a login that may not see every table (neither the role, nor the owner, nor `VIEW DEFINITION`), or that can
  maintain none, makes the call throw an `InvalidOperationException`;
- without `VIEW DATABASE STATE`, `RebuildIndexes` throws; `UpdateStatistics` does not need it.

## Start with a dry run

<!-- compiled: MaintenanceDryRun1 -->
```cs
services.AddSqlServerMaintenance(o =>
{
    o.ConnectionString = maintenanceConnectionString;
    o.DryRun = true;   // measures and reports, changes nothing
});
```

The report then lists what a pass would do, with the size of each index. Read it before the first real pass: a large
database may need several nights, and a longer budget for the first of them.

## Timer function

For Azure Functions (isolated worker), with the registration above in `Program.cs`:

<!-- compiled: MaintenanceTimer1 -->
```cs
public class NightlyMaintenance(ISqlServerMaintenance maintenance, ILogger<NightlyMaintenance> logger)
{
    //Six fields, the first being the seconds. The times are UTC.
    [Function("UpdateStatistics")]
    public async Task Statistics([TimerTrigger("0 0 6 * * *")] TimerInfo timer, CancellationToken cancellationToken)
    {
        if (!Missed(timer))
            logger.LogReport(await maintenance.UpdateStatistics(cancellationToken));
    }

    [Function("RebuildIndexes")]
    public async Task Indexes([TimerTrigger("0 30 6 * * *")] TimerInfo timer, CancellationToken cancellationToken)
    {
        if (!Missed(timer))
            logger.LogReport(await maintenance.RebuildIndexes(cancellationToken));
    }

    //A run made late, the application having been stopped at its hour, would work in the day.
    private bool Missed(TimerInfo timer)
    {
        if (timer.IsPastDue)
            logger.LogWarning("A maintenance run was missed: nothing is done until the next one.");
        return timer.IsPastDue;
    }
}
```

<!-- compiled: MaintenanceReport1 -->
```cs
public static class MaintenanceLog
{
    public static void LogReport(this ILogger logger, MaintenanceReport report)
    {
        if (!logger.IsEnabled(LogLevel.Information))
            return;

        logger.LogInformation("Maintenance {Status}: {Examined} examined, {Acted} reported, {Duration}.",
            report.Status, report.Examined, report.Operations.Count, report.Duration);

        foreach (var operation in report.Operations)
        {
            logger.LogInformation("{Outcome} {Schema}.{Table} {Name}: {SizeMB:F0} MB, measure {Measure:F1}, {Duration}",
                operation.Outcome, operation.Schema, operation.Table, operation.Name, operation.SizeMB, operation.Measure, operation.Duration);
        }
    }
}
```

- **Time zone.** The schedule is in UTC. The app setting `WEBSITE_TIME_ZONE` changes that, but not on Linux in a
  Consumption or Flex Consumption plan: there, write the UTC time.
- **First run.** The first occurrence after the deployment: leave `RunOnStartup` unset, or each restart starts a pass
  in the middle of the day.
- **Missed run.** When the application was stopped at the hour of a run, the timer makes it up at the next start. The
  sample leaves it to the next night.
- **Function timeout.** The function must outlive the budget, 25 minutes by default. Set `functionTimeout` in
  `host.json` to `00:30:00`. A Consumption plan stops a function after 5 minutes unless told otherwise, and 10
  minutes at most: set `functionTimeout` to `00:10:00` there, `TimeBudget` to 8 minutes, and `IndexLockWait` to
  1 minute.

## Background service

<!-- compiled: MaintenanceService1 -->
```cs
public class MaintenanceService(ISqlServerMaintenance maintenance, ILogger<MaintenanceService> logger) : BackgroundService
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("America/Toronto");
    private static readonly TimeOnly At = new(2, 0);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            //The first run waits for the night too: a deployment in the day starts no maintenance.
            await Task.Delay(UntilNext(DateTimeOffset.UtcNow), stoppingToken);
            try
            {
                logger.LogReport(await maintenance.UpdateStatistics(stoppingToken));
                logger.LogReport(await maintenance.RebuildIndexes(stoppingToken));
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(exception, "The maintenance of the night failed.");
            }
        }
    }

    public static TimeSpan UntilNext(DateTimeOffset now)
    {
        var local = TimeZoneInfo.ConvertTime(now, Zone).DateTime;
        var next = DateOnly.FromDateTime(local).ToDateTime(At);
        //A minute of margin: a timer that fires a little early must not run the night twice.
        if (next <= local.AddMinutes(1))
            next = next.AddDays(1);
        //The night the clocks jump forward has no 2:00.
        while (Zone.IsInvalidTime(next))
            next = next.AddHours(1);
        return TimeZoneInfo.ConvertTimeToUtc(next, Zone) - now.UtcDateTime;
    }
}
```

<!-- compiled: MaintenanceService2 -->
```cs
services.AddSqlServerMaintenance(o => o.ConnectionString = maintenanceConnectionString);
services.AddHostedService<MaintenanceService>();
```

`LogReport` is the one of the timer function above. Put your time zone and your quiet hour in place of these. Every
instance of the application runs the service: the lock keeps their passes from overlapping.

## Options

| Option | Default | Meaning |
|---|---:|---|
| `TimeBudget` | 25 min | The pass ends by then |
| `DryRun` | `false` | Measure and report, change nothing |
| `StatisticsMinModifications` | 1,000 | Modified rows: both thresholds must be reached to refresh |
| `StatisticsMinModifiedPercent` | 1 | Modified rows, in percent of the table |
| `StatisticsFullScanMaxSizeMB` | 128 | Full scan up to this size of table, the server's sample beyond |
| `IndexMinPages` | 1,000 | Smaller indexes are ignored (a page is 8 KB) |
| `IndexMinFullnessPercent` | 75 | Rebuild below |
| `IndexFillFactor` | 90 | For an index that has none of its own |
| `IndexMaxSizeMB` | 1,024 | Larger ones are reported, not rebuilt |
| `IndexRebuildMBPerMinute` | 60 | Used to estimate whether a rebuild fits in the time left |
| `IndexLockWait` | 5 min | How long a rebuild waits for its lock; online, rounded up to whole minutes, at least one |
| `AllowOfflineRebuild` | `false` | See [Editions](#editions) |

The defaults come from measurements on a small Azure SQL tier. Adjust them from the reports:

| In the report | What to change |
|---|---|
| Durations of rebuilds well under or over size ÷ 60 MB per minute | `IndexRebuildMBPerMinute` |
| `LeftForNextPass` night after night | A longer `TimeBudget`, or another night for each operation |
| `TooLarge` | `IndexMaxSizeMB`, with the budget to hold it, or rebuild that index by hand |
| `Failed` with a lock timeout | A quieter hour, or a longer `IndexLockWait` |

A rebuild is started only if its estimate plus `IndexLockWait` fits in the time left: with a short budget, lower
`IndexLockWait` too.

A rebuilt index keeps the fill factor it was rebuilt with: it then has one of its own, and a later change of
`IndexFillFactor` does not reach it.

A rebuild cannot always fill the pages to the fill factor: wide rows, or rows of very different sizes, leave room
unused. `IndexMinFullnessPercent` is lowered for such an index, and never raised.

Keep `IndexMinPages` well above a few hundred. A parallel rebuild leaves some pages part filled, about one per
processor, mostly on tables with `xml`, spatial or `max` columns. On a tiny index that is enough to make it due
again at every pass.

## Reading the report

`Status` is `Completed`, `TimeBudgetReached`, or `AlreadyRunning`. `Examined` counts what was looked at; an object
that needed nothing is only counted. Each other one has an operation:

| `Outcome` | Meaning |
|---|---|
| `Done` | Refreshed or rebuilt |
| `WouldDo` | Due, in a dry run |
| `TooLarge` | Due, and larger than `IndexMaxSizeMB` |
| `LeftForNextPass` | Due, and the budget left no room for it |
| `NotPermitted` | The login lacks the rights on the table |
| `Failed` | See `Error`; the pass went on |

`Measure` is the percentage of modified rows of a statistic, or the fullness in percent of the pages of an index.
Each operation also writes one log line as it ends: information when done, warning when left out, error when failed.

A database that cannot be reached throws, and so does a cancellation by the caller. The end of the budget does not.

## Editions

Online rebuilds exist on Azure SQL Database, Azure SQL Managed Instance, and SQL Server Enterprise and Developer. On
Standard and Express, `RebuildIndexes` throws a `NotSupportedException` before any work. `AllowOfflineRebuild`
makes it rebuild offline instead.

**An offline rebuild blocks the table**, reads and writes, while it runs, and also while it waits for its lock, for
`IndexLockWait` at most. Use it only when nothing reads the database at that hour.

`UpdateStatistics` and `DryRun` work on every edition.

## Limits

- An index whose rows differ extremely in size, a few very long ones among many short ones, may still be rebuilt at
  every pass: how full a rebuild leaves it cannot be told in advance.

- The clustered index of a table with an `image`, `text` or `ntext` column cannot be rebuilt online: when due, it is
  reported `Failed` at every pass.
- A read-only database can only be looked at, with `DryRun`.
