using Microsoft.Extensions.Logging;

namespace cl2j.Database.SqlServer.Maintenance
{
    //A pass: the rights, the lock, the list, what is due, what fits, the report.
    internal sealed class SqlServerMaintenance(SqlServerMaintenanceOptions options, IMaintenanceStore store, TimeProvider timeProvider, ILogger logger) : ISqlServerMaintenance
    {
        public Task<MaintenanceReport> UpdateStatistics(CancellationToken cancellationToken = default)
            => Run(rebuilds: false, Statistics, cancellationToken);

        public Task<MaintenanceReport> RebuildIndexes(CancellationToken cancellationToken = default)
            => Run(rebuilds: true, Indexes, cancellationToken);

        private async Task<MaintenanceReport> Run(bool rebuilds, Func<MaintenancePass, Rights, CancellationToken, Task> work, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var pass = new MaintenancePass(options.TimeBudget, timeProvider, logger, cancellationToken);
            try
            {
                var rights = await store.GetRights(pass.Token);
                Check(rights, rebuilds);

                await using var held = await store.TryLock(pass.Token);
                if (held is null)
                {
                    logger.LogInformation("Another maintenance pass runs on this database: nothing was done.");
                    return pass.Report(MaintenancePassStatus.AlreadyRunning);
                }

                foreach (var table in rights.Refused)
                    pass.Add(new MaintenanceOperation(MaintenanceTarget.Table, table.Schema, table.Table, null, Pages.ToMB(table.Pages), null, MaintenanceOutcome.NotPermitted, TimeSpan.Zero, null));

                await work(pass, rights, cancellationToken);
            }
            //SqlClient does not always report a cancelled statement as a cancellation.
            catch (Exception exception) when (cancellationToken.IsCancellationRequested && exception is not OperationCanceledException)
            {
                throw new OperationCanceledException("The maintenance pass was cancelled.", exception, cancellationToken);
            }
            //The end of the budget, met while reading the database.
            catch (Exception) when (!cancellationToken.IsCancellationRequested && pass.IsOver)
            {
                pass.LeaveSome();
            }

            return pass.Report();
        }

        //What would make every operation fail, or make nothing look due, is said once, before any work.
        private void Check(Rights rights, bool rebuilds)
        {
            if (rebuilds && !options.DryRun && !rights.HasOnlineRebuild && !options.AllowOfflineRebuild)
                throw new NotSupportedException($"This edition of SQL Server has no online index rebuild, and an offline one blocks the table. Set {nameof(SqlServerMaintenanceOptions.AllowOfflineRebuild)} to accept it.");

            if (!options.DryRun && rights.ReadOnly)
                throw new InvalidOperationException("The database is read-only: nothing can be maintained on it. Only a dry run can be made there.");

            if (!rights.SeesEveryTable || (rights.Tables > 0 && rights.Refused.Count == rights.Tables))
                throw new InvalidOperationException("The login lacks the rights of the maintenance: it may not see every table, or may maintain none. Add it to the role db_ddladmin and grant it VIEW DATABASE STATE.");

            if (rebuilds && !rights.CanReadState)
                throw new InvalidOperationException("The login cannot read how full the indexes are. Grant it VIEW DATABASE STATE.");
        }

        private async Task Statistics(MaintenancePass pass, Rights rights, CancellationToken caller)
        {
            var statistics = (await store.GetStatistics(pass.Token)).Where(s => rights.Permits(s.Schema, s.Table)).ToList();
            pass.Examined = statistics.Count;

            foreach (var statistic in StatisticsRules.InOrder(statistics.Where(s => StatisticsRules.IsDue(s, options))))
            {
                var measure = statistic.Rows == 0 ? (double?)null : statistic.Modifications * 100.0 / statistic.Rows;
                var operation = new MaintenanceOperation(MaintenanceTarget.Statistic, statistic.Schema, statistic.Table, statistic.Name, Pages.ToMB(statistic.Pages), measure, MaintenanceOutcome.WouldDo, TimeSpan.Zero, null);
                if (options.DryRun)
                    pass.Add(operation);
                else
                    await pass.Run(operation, token => store.UpdateStatistic(statistic, StatisticsRules.UsesFullScan(statistic, options), token));
            }
        }

        private async Task Indexes(MaintenancePass pass, Rights rights, CancellationToken caller)
        {
            var indexes = (await store.GetIndexes(options.IndexMinPages, pass.Token)).Where(i => rights.Permits(i.Schema, i.Table)).ToList();
            var due = await Measure(pass, indexes, caller);

            foreach (var facts in IndexRules.RebuildOrder(due, options))
            {
                var index = facts.Index;
                var operation = Operation(index, facts.FullnessPercent);
                if (IndexRules.IsTooLarge(index, options))
                    pass.Add(operation with { Outcome = MaintenanceOutcome.TooLarge });
                else if (options.DryRun)
                    pass.Add(operation);
                //Cancelled, a rebuild loses all its work: one that would not end in time is not started.
                else if (pass.Elapsed + IndexRules.Estimate(index, options) > options.TimeBudget)
                    pass.Add(operation with { Outcome = MaintenanceOutcome.LeftForNextPass });
                else
                    await pass.Run(operation, token => store.RebuildIndex(index, index.FillFactor > 0 ? index.FillFactor : options.IndexFillFactor, rights.HasOnlineRebuild, options.IndexLockWait, token));
            }
        }

        //The indexes due, of those that half of the budget leaves the time to measure.
        private async Task<List<IndexFacts>> Measure(MaintenancePass pass, IReadOnlyList<IndexSize> indexes, CancellationToken caller)
        {
            var half = options.TimeBudget / 2;
            var left = half - pass.Elapsed;
            using var limit = new CancellationTokenSource(left > TimeSpan.Zero ? left : TimeSpan.Zero, timeProvider);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(pass.Token, limit.Token);

            List<IndexFacts> due = [];
            foreach (var index in IndexRules.MeasuringOrder(indexes, DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime)))
            {
                caller.ThrowIfCancellationRequested();
                if (pass.Elapsed >= half)
                {
                    pass.LeaveSome();
                    break;
                }

                IndexFacts? facts;
                Exception error;
                try
                {
                    facts = await store.Measure(index, linked.Token);
                    error = new InvalidOperationException("The index no longer exists, or holds no page.");
                }
                catch (Exception exception) when (!caller.IsCancellationRequested)
                {
                    //The timer may fire a moment before the clock reaches half of the budget.
                    if (limit.IsCancellationRequested || pass.Elapsed >= half)
                    {
                        pass.LeaveSome();
                        break;
                    }
                    facts = null;
                    error = exception;
                }

                pass.Examined++;
                if (facts is null)
                    pass.Add(Operation(index, null) with { Outcome = MaintenanceOutcome.Failed, Error = error });
                else if (IndexRules.IsDue(facts, options))
                    due.Add(facts);
            }
            return due;
        }

        private static MaintenanceOperation Operation(IndexSize index, double? fullness)
            => new(MaintenanceTarget.Index, index.Schema, index.Table, index.Name, Pages.ToMB(index.Pages), fullness, MaintenanceOutcome.WouldDo, TimeSpan.Zero, null);
    }
}
