using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace cl2j.Database.SqlServer.Maintenance.Tests
{
    public class MaintenancePassTests
    {
        private readonly FakeStore store = new();
        private readonly FakeTimeProvider clock = new(new DateTimeOffset(2026, 3, 10, 2, 0, 0, TimeSpan.Zero));
        private readonly ListLogger log = new();
        private readonly SqlServerMaintenanceOptions options = new() { ConnectionString = "unused" };

        private static CancellationToken Token => TestContext.Current.CancellationToken;

        private SqlServerMaintenance Maintenance => new(options, store, clock, log);

        //12,800 pages are 100 MB: 1 min 40 s at 60 MB a minute, plus the 5 minutes of the lock wait.
        private static IndexSize Index(string name, long pages = 12800, int fillFactor = 0) => new("dbo", "t", name, pages, fillFactor);

        private static StatisticFacts Statistic(string name, long modifications = 5000, long rows = 10000, long pages = 1280) => new("dbo", "t", name, rows, modifications, pages);

        private static (string, MaintenanceOutcome)[] Outcomes(MaintenanceReport report)
            => [.. report.Operations.Select(o => (o.Name ?? o.Table, o.Outcome)).OrderBy(o => o.Item1, StringComparer.Ordinal)];

        [Fact]
        public async Task The_statistics_pass_checks_the_rights_takes_the_lock_lists_and_updates_the_most_modified_first()
        {
            store.Statistics.AddRange([Statistic("little", 2000), Statistic("much", 9000), Statistic("fine", 10), Statistic("big", 5000, pages: 128 * 129)]);

            var report = await Maintenance.UpdateStatistics(Token);

            Assert.Equal(["rights", "lock", "statistics", "update much", "update big", "update little", "release"], store.Calls);
            Assert.Equal([("much", true), ("big", false), ("little", true)], store.Updates);
            Assert.Equal((MaintenancePassStatus.Completed, 4), (report.Status, report.Examined));
            var first = report.Operations[0];
            Assert.Equal(new MaintenanceOperation(MaintenanceTarget.Statistic, "dbo", "t", "much", 10, 90, MaintenanceOutcome.Done, TimeSpan.Zero, null), first);
            Assert.Equal(3, report.Operations.Count);
        }

        [Fact]
        public async Task A_statistic_built_on_no_row_has_no_percentage()
        {
            store.Statistics.Add(Statistic("empty", 5000, rows: 0));

            var report = await Maintenance.UpdateStatistics(Token);

            Assert.Null(Assert.Single(report.Operations).Measure);
        }

        [Fact]
        public async Task The_index_pass_measures_then_rebuilds_the_emptiest_first()
        {
            store.Indexes.AddRange([Index("a"), Index("b"), Index("c")]);
            store.OnMeasure = (i, _) => Task.FromResult<IndexFacts?>(new(i, i.Name switch { "a" => 60, "b" => 20, _ => 80 }, 100));

            var report = await Maintenance.RebuildIndexes(Token);

            var order = IndexRules.MeasuringOrder(store.Indexes, new DateOnly(2026, 3, 10)).Select(i => "measure " + i.Name);
            Assert.Equal(["rights", "lock", "indexes 1000", .. order, "rebuild b", "rebuild a", "release"], store.Calls);
            Assert.Equal((MaintenancePassStatus.Completed, 3), (report.Status, report.Examined));
            Assert.Equal(new MaintenanceOperation(MaintenanceTarget.Index, "dbo", "t", "b", 100, 20, MaintenanceOutcome.Done, TimeSpan.Zero, null), report.Operations[0]);
            Assert.Equal(2, report.Operations.Count);
        }

        [Fact]
        public async Task A_rebuild_keeps_the_fill_factor_of_the_index_and_waits_as_long_as_the_options_say()
        {
            options.IndexLockWait = TimeSpan.FromMinutes(2);
            store.Indexes.AddRange([Index("own", fillFactor: 70), Index("none")]);

            await Maintenance.RebuildIndexes(Token);

            Assert.Equal([("none", 90, true, TimeSpan.FromMinutes(2)), ("own", 70, true, TimeSpan.FromMinutes(2))], store.Rebuilds.OrderBy(r => r.Name, StringComparer.Ordinal));
        }

        [Theory]
        [InlineData(3)]
        [InlineData(5)]
        [InlineData(8)]
        public async Task An_edition_that_rebuilds_online_never_rebuilds_offline(int edition)
        {
            options.AllowOfflineRebuild = true;
            store.Rights = store.Rights with { EngineEdition = edition };
            store.Indexes.Add(Index("a"));

            await Maintenance.RebuildIndexes(Token);

            Assert.True(Assert.Single(store.Rebuilds).Online);
        }

        [Theory]
        [InlineData(2)]
        [InlineData(4)]
        public async Task An_edition_without_online_rebuild_is_refused_before_any_work(int edition)
        {
            store.Rights = store.Rights with { EngineEdition = edition };

            var error = await Assert.ThrowsAsync<NotSupportedException>(() => Maintenance.RebuildIndexes(Token));

            Assert.Contains("AllowOfflineRebuild", error.Message, StringComparison.Ordinal);
            Assert.Equal(["rights"], store.Calls);
        }

        [Fact]
        public async Task An_edition_without_online_rebuild_rebuilds_offline_when_allowed()
        {
            options.AllowOfflineRebuild = true;
            store.Rights = store.Rights with { EngineEdition = 4 };
            store.Indexes.Add(Index("a"));

            await Maintenance.RebuildIndexes(Token);

            Assert.False(Assert.Single(store.Rebuilds).Online);
        }

        [Fact]
        public async Task A_dry_run_and_the_statistics_work_on_every_edition()
        {
            store.Rights = store.Rights with { EngineEdition = 4 };
            store.Statistics.Add(Statistic("s"));
            store.Indexes.Add(Index("a"));

            Assert.Equal(MaintenanceOutcome.Done, Assert.Single((await Maintenance.UpdateStatistics(Token)).Operations).Outcome);
            options.DryRun = true;
            Assert.Equal(MaintenanceOutcome.WouldDo, Assert.Single((await Maintenance.RebuildIndexes(Token)).Operations).Outcome);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task A_read_only_database_is_one_clear_error_and_not_one_failure_an_object(bool indexes)
        {
            store.Rights = store.Rights with { ReadOnly = true };

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => indexes ? Maintenance.RebuildIndexes(Token) : Maintenance.UpdateStatistics(Token));

            Assert.Contains("read-only", error.Message, StringComparison.Ordinal);
            Assert.Equal(["rights"], store.Calls);
        }

        [Fact]
        public async Task A_read_only_database_can_be_looked_at()
        {
            options.DryRun = true;
            store.Rights = store.Rights with { ReadOnly = true };
            store.Indexes.Add(Index("a"));

            Assert.Single((await Maintenance.RebuildIndexes(Token)).Operations);
        }

        [Fact]
        public async Task A_login_that_may_not_see_every_table_throws()
        {
            store.Rights = store.Rights with { SeesEveryTable = false };

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Maintenance.UpdateStatistics(Token));

            Assert.Contains("db_ddladmin", error.Message, StringComparison.Ordinal);
            Assert.Equal(["rights"], store.Calls);
        }

        [Fact]
        public async Task A_login_with_the_rights_on_no_table_throws()
        {
            store.Rights = new([new("dbo", "a", 1), new("dbo", "b", 1)], 2, true, true, 5, false);

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Maintenance.UpdateStatistics(Token));

            Assert.Contains("db_ddladmin", error.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task A_database_without_a_table_is_a_completed_pass()
        {
            store.Rights = store.Rights with { Tables = 0 };

            var report = await Maintenance.RebuildIndexes(Token);

            Assert.Equal((MaintenancePassStatus.Completed, 0, 0), (report.Status, report.Examined, report.Operations.Count));
            Assert.DoesNotContain(log.Entries, e => e.Level >= LogLevel.Information);
        }

        [Fact]
        public async Task A_table_without_the_rights_is_reported_and_left_alone()
        {
            store.Rights = store.Rights with { Refused = [new("dbo", "t", 256)] };
            store.Statistics.AddRange([Statistic("s"), Statistic("s2") with { Table = "u" }]);
            store.Indexes.AddRange([Index("a"), Index("b") with { Table = "u" }]);

            var statistics = await Maintenance.UpdateStatistics(Token);
            var indexes = await Maintenance.RebuildIndexes(Token);

            var refused = new MaintenanceOperation(MaintenanceTarget.Table, "dbo", "t", null, 2, null, MaintenanceOutcome.NotPermitted, TimeSpan.Zero, null);
            Assert.Equal(refused, statistics.Operations[0]);
            Assert.Equal(refused, indexes.Operations[0]);
            Assert.Equal(["update s2"], store.Calls.Where(c => c.StartsWith("update", StringComparison.Ordinal)));
            Assert.Equal(["measure b", "rebuild b"], store.Calls.Where(c => c.StartsWith("measure", StringComparison.Ordinal) || c.StartsWith("rebuild", StringComparison.Ordinal)));
            Assert.Equal((1, 1), (statistics.Examined, indexes.Examined));
        }

        [Fact]
        public async Task The_state_of_the_database_is_needed_to_rebuild_and_not_to_update_statistics()
        {
            store.Rights = store.Rights with { CanReadState = false };
            store.Statistics.Add(Statistic("s"));

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Maintenance.RebuildIndexes(Token));
            var report = await Maintenance.UpdateStatistics(Token);

            Assert.Contains("VIEW DATABASE STATE", error.Message, StringComparison.Ordinal);
            Assert.Single(report.Operations);
        }

        [Fact]
        public async Task A_pass_that_finds_another_one_running_does_nothing()
        {
            store.Locked = true;

            var report = await Maintenance.RebuildIndexes(Token);

            Assert.Equal((MaintenancePassStatus.AlreadyRunning, 0, 0), (report.Status, report.Examined, report.Operations.Count));
            Assert.Equal(["rights", "lock"], store.Calls);
            Assert.Equal(LogLevel.Information, Assert.Single(log.Entries).Level);
        }

        [Fact]
        public async Task A_dry_run_reports_what_it_would_do_and_changes_nothing()
        {
            options.DryRun = true;
            options.TimeBudget = TimeSpan.FromMinutes(1);
            store.Statistics.Add(Statistic("s"));
            store.Indexes.AddRange([Index("a"), Index("huge", 128 * 1025)]);

            var statistics = await Maintenance.UpdateStatistics(Token);
            var indexes = await Maintenance.RebuildIndexes(Token);

            Assert.Equal([("s", MaintenanceOutcome.WouldDo)], Outcomes(statistics));
            //No time is asked of a rebuild that does not run.
            Assert.Equal([("a", MaintenanceOutcome.WouldDo), ("huge", MaintenanceOutcome.TooLarge)], Outcomes(indexes));
            Assert.Empty(store.Updates);
            Assert.Empty(store.Rebuilds);
            Assert.Equal(MaintenancePassStatus.Completed, indexes.Status);
        }

        [Fact]
        public async Task A_large_index_is_reported_only_when_it_is_due()
        {
            store.Indexes.AddRange([Index("empty", 128 * 1025), Index("full", 128 * 1025)]);
            store.OnMeasure = (i, _) => Task.FromResult<IndexFacts?>(new(i, i.Name == "empty" ? 40 : 90, 100));

            var report = await Maintenance.RebuildIndexes(Token);

            Assert.Equal([("empty", MaintenanceOutcome.TooLarge)], Outcomes(report));
            Assert.Empty(store.Rebuilds);
            Assert.Equal(MaintenancePassStatus.Completed, report.Status);
        }

        [Fact]
        public async Task One_failure_does_not_stop_the_pass()
        {
            var broken = new InvalidTimeZoneException("broken");
            store.Statistics.AddRange([Statistic("first", 9000), Statistic("second")]);
            store.OnAction = (name, _) => name == "first" ? Task.FromException(broken) : Task.CompletedTask;

            var report = await Maintenance.UpdateStatistics(Token);

            Assert.Equal([("first", MaintenanceOutcome.Failed), ("second", MaintenanceOutcome.Done)], Outcomes(report));
            Assert.Same(broken, report.Operations[0].Error);
            Assert.Equal(MaintenancePassStatus.Completed, report.Status);
        }

        [Fact]
        public async Task An_index_that_cannot_be_measured_or_is_gone_is_reported_and_the_pass_goes_on()
        {
            var broken = new InvalidTimeZoneException("broken");
            store.Indexes.AddRange([Index("broken"), Index("gone"), Index("a")]);
            store.OnMeasure = (i, _) => i.Name switch
            {
                "broken" => Task.FromException<IndexFacts?>(broken),
                "gone" => Task.FromResult<IndexFacts?>(null),
                _ => Task.FromResult<IndexFacts?>(FakeStore.HalfEmpty(i))
            };

            var report = await Maintenance.RebuildIndexes(Token);

            Assert.Equal([("a", MaintenanceOutcome.Done), ("broken", MaintenanceOutcome.Failed), ("gone", MaintenanceOutcome.Failed)], Outcomes(report));
            Assert.Same(broken, report.Operations.Single(o => o.Name == "broken").Error);
            Assert.NotNull(report.Operations.Single(o => o.Name == "gone").Error);
            Assert.Null(report.Operations.Single(o => o.Name == "gone").Measure);
            Assert.Equal((MaintenancePassStatus.Completed, 3), (report.Status, report.Examined));
        }

        [Fact]
        public async Task Nothing_starts_after_the_deadline()
        {
            store.Statistics.AddRange([Statistic("first", 9000), Statistic("second"), Statistic("third", 2000)]);
            store.OnAction = (_, _) =>
            {
                clock.Advance(options.TimeBudget);
                return Task.CompletedTask;
            };

            var report = await Maintenance.UpdateStatistics(Token);

            Assert.Equal(["update first"], store.Calls.Where(c => c.StartsWith("update", StringComparison.Ordinal)));
            Assert.Equal([("first", MaintenanceOutcome.Done), ("second", MaintenanceOutcome.LeftForNextPass), ("third", MaintenanceOutcome.LeftForNextPass)], Outcomes(report));
            Assert.Equal(MaintenancePassStatus.TimeBudgetReached, report.Status);
            Assert.Equal(options.TimeBudget, report.Duration);
            Assert.Equal(options.TimeBudget, report.Operations[0].Duration);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task A_statement_cut_at_the_deadline_is_left_for_the_next_pass_and_has_not_failed(bool asCancellation)
        {
            store.Statistics.Add(Statistic("s"));
            store.OnAction = async (_, token) =>
            {
                clock.Advance(options.TimeBudget);
                Assert.True(token.IsCancellationRequested);
                await Task.Yield();
                //SqlClient gives either, depending on where the cancellation finds the statement.
                if (asCancellation)
                    token.ThrowIfCancellationRequested();
                throw new InvalidTimeZoneException("A severe error occurred on the current command.");
            };

            var report = await Maintenance.UpdateStatistics(Token);

            var cut = Assert.Single(report.Operations);
            Assert.Equal((MaintenanceOutcome.LeftForNextPass, null), (cut.Outcome, cut.Error));
            Assert.Equal(options.TimeBudget, cut.Duration);
            Assert.Equal(MaintenancePassStatus.TimeBudgetReached, report.Status);
        }

        [Theory]
        [InlineData("rights")]
        [InlineData("list")]
        public async Task A_deadline_reached_before_any_operation_ends_the_pass(string step)
        {
            Func<CancellationToken, Task> late = token =>
            {
                clock.Advance(options.TimeBudget);
                token.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            };
            if (step == "rights") store.OnRights = late;
            else store.OnList = late;

            var report = await Maintenance.UpdateStatistics(Token);

            Assert.Equal((MaintenancePassStatus.TimeBudgetReached, 0), (report.Status, report.Operations.Count));
        }

        [Fact]
        public async Task A_cancellation_by_the_caller_throws_before_anything()
        {
            using var caller = new CancellationTokenSource();
            await caller.CancelAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Maintenance.UpdateStatistics(caller.Token));

            Assert.Empty(store.Calls);
        }

        [Theory]
        [InlineData("update")]
        [InlineData("rebuild")]
        [InlineData("measure")]
        [InlineData("list")]
        public async Task A_cancellation_by_the_caller_throws_and_releases_the_lock(string step)
        {
            using var caller = new CancellationTokenSource();
            store.Statistics.AddRange([Statistic("s"), Statistic("s2")]);
            store.Indexes.AddRange([Index("a"), Index("b")]);
            Task Stop()
            {
                caller.Cancel();
                //Whatever the statement throws once it is cancelled.
                return Task.FromException(new InvalidTimeZoneException("A severe error occurred on the current command."));
            }
            if (step is "update" or "rebuild") store.OnAction = (_, _) => Stop();
            if (step == "measure") store.OnMeasure = async (i, _) => { await Stop(); return null; };
            if (step == "list") store.OnList = _ => Stop();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => step == "update" ? Maintenance.UpdateStatistics(caller.Token) : Maintenance.RebuildIndexes(caller.Token));

            Assert.Equal("release", store.Calls[^1]);
            Assert.Single(store.Calls, c => c.StartsWith(step == "list" ? "indexes" : step, StringComparison.Ordinal));
        }

        [Fact]
        public async Task A_cancellation_by_the_caller_that_comes_between_two_operations_throws()
        {
            using var caller = new CancellationTokenSource();
            store.Statistics.AddRange([Statistic("s"), Statistic("s2")]);
            store.OnAction = (_, _) => caller.CancelAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Maintenance.UpdateStatistics(caller.Token));

            Assert.Single(store.Updates);
        }

        [Fact]
        public async Task A_pass_that_fails_frees_the_lock()
        {
            store.OnList = _ => Task.FromException(new InvalidTimeZoneException("broken"));

            await Assert.ThrowsAsync<InvalidTimeZoneException>(() => Maintenance.UpdateStatistics(Token));

            Assert.Equal(["rights", "lock", "statistics", "release"], store.Calls);
        }

        //A timer may fire a few milliseconds before the clock says its time has come.
        [Fact]
        public async Task A_measure_cut_a_moment_before_half_of_the_budget_has_not_failed()
        {
            var early = new EarlyTimers(TimeSpan.FromMilliseconds(15));
            store.Indexes.Add(Index("a"));
            store.OnMeasure = (_, token) =>
            {
                early.Advance(options.TimeBudget / 2 - TimeSpan.FromMilliseconds(10));
                token.ThrowIfCancellationRequested();
                return Task.FromResult<IndexFacts?>(null);
            };

            var report = await new SqlServerMaintenance(options, store, early, log).RebuildIndexes(Token);

            Assert.Equal((MaintenancePassStatus.TimeBudgetReached, 0, 0), (report.Status, report.Examined, report.Operations.Count));
        }

        private sealed class EarlyTimers(TimeSpan lead) : FakeTimeProvider
        {
            public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
                => base.CreateTimer(callback, state, dueTime > lead ? dueTime - lead : dueTime, period);
        }

        [Fact]
        public async Task A_database_that_cannot_be_read_throws()
        {
            store.OnRights = _ => Task.FromException(new InvalidTimeZoneException("unreachable"));

            await Assert.ThrowsAsync<InvalidTimeZoneException>(() => Maintenance.UpdateStatistics(Token));
        }

        [Fact]
        public async Task Measuring_stops_at_half_of_the_budget_and_what_was_found_is_rebuilt()
        {
            store.Indexes.AddRange([Index("a"), Index("b"), Index("c"), Index("d")]);
            store.OnMeasure = (i, _) =>
            {
                clock.Advance(TimeSpan.FromMinutes(7));
                return Task.FromResult<IndexFacts?>(FakeStore.HalfEmpty(i));
            };

            var report = await Maintenance.RebuildIndexes(Token);

            //7 and 14 minutes of the 25: the third is not measured.
            Assert.Equal((MaintenancePassStatus.TimeBudgetReached, 2), (report.Status, report.Examined));
            Assert.Equal(2, store.Calls.Count(c => c.StartsWith("measure", StringComparison.Ordinal)));
            Assert.Equal(2, report.Operations.Count(o => o.Outcome == MaintenanceOutcome.Done));
        }

        [Fact]
        public async Task A_measure_still_running_at_half_of_the_budget_is_cut()
        {
            store.Indexes.AddRange([Index("a"), Index("b")]);
            store.OnMeasure = (_, token) =>
            {
                clock.Advance(options.TimeBudget / 2);
                token.ThrowIfCancellationRequested();
                return Task.FromResult<IndexFacts?>(null);
            };

            var report = await Maintenance.RebuildIndexes(Token);

            Assert.Equal((MaintenancePassStatus.TimeBudgetReached, 0, 0), (report.Status, report.Examined, report.Operations.Count));
            Assert.Single(store.Calls, c => c.StartsWith("measure", StringComparison.Ordinal));
        }

        [Fact]
        public async Task A_rebuild_that_would_not_fit_is_left_and_a_smaller_one_after_it_still_runs()
        {
            options.TimeBudget = TimeSpan.FromMinutes(10);
            //600 MB are 10 minutes of rebuild: the emptiest, and too long.
            store.Indexes.AddRange([Index("long", 128 * 600), Index("short")]);
            store.OnMeasure = (i, _) => Task.FromResult<IndexFacts?>(new(i, i.Name == "long" ? 10 : 40, 100));

            var report = await Maintenance.RebuildIndexes(Token);

            Assert.Equal(["long", "short"], report.Operations.Select(o => o.Name));
            Assert.Equal([MaintenanceOutcome.LeftForNextPass, MaintenanceOutcome.Done], report.Operations.Select(o => o.Outcome));
            Assert.Equal(MaintenancePassStatus.TimeBudgetReached, report.Status);
        }

        [Theory]
        [InlineData(0, MaintenanceOutcome.Done)]
        [InlineData(1, MaintenanceOutcome.LeftForNextPass)]
        public async Task A_rebuild_fits_when_it_ends_by_the_deadline(int secondsLate, MaintenanceOutcome expected)
        {
            //100 MB at 60 a minute is 100 s, and the lock wait 300 s.
            options.TimeBudget = TimeSpan.FromSeconds(1000);
            store.Indexes.Add(Index("a"));
            store.OnMeasure = (i, _) =>
            {
                clock.Advance(TimeSpan.FromSeconds(600 + secondsLate));
                return Task.FromResult<IndexFacts?>(FakeStore.HalfEmpty(i));
            };

            var report = await Maintenance.RebuildIndexes(Token);

            Assert.Equal(expected, Assert.Single(report.Operations).Outcome);
        }

        [Fact]
        public async Task Each_operation_writes_one_line_as_it_ends()
        {
            store.Rights = store.Rights with { Refused = [new("dbo", "refused", 128)] };
            store.Indexes.AddRange([Index("done"), Index("broken"), Index("huge", 128 * 2000), Index("long", 128 * 1000)]);
            options.IndexRebuildMBPerMinute = 10;
            store.OnAction = (name, _) => name == "broken" ? Task.FromException(new InvalidTimeZoneException("broken")) : Task.CompletedTask;

            var report = await Maintenance.RebuildIndexes(Token);

            var lines = log.Entries.Where(e => e.Level >= LogLevel.Information).ToList();
            Assert.Equal(report.Operations.Count, lines.Count);
            LogLevel Level(string name) => Assert.Single(lines, l => l.Message.Contains(name, StringComparison.Ordinal)).Level;
            Assert.Equal(LogLevel.Information, Level("[done]"));
            Assert.Equal(LogLevel.Error, Level("[broken]"));
            Assert.Equal(LogLevel.Warning, Level("[huge]"));
            Assert.Equal(LogLevel.Warning, Level("[long]"));
            Assert.Equal(LogLevel.Warning, Level("[refused]"));
            Assert.NotNull(Assert.Single(lines, l => l.Level == LogLevel.Error).Error);
        }

        [Fact]
        public async Task A_dry_run_writes_its_lines_as_information()
        {
            options.DryRun = true;
            store.Statistics.Add(Statistic("s"));

            await Maintenance.UpdateStatistics(Token);

            Assert.Equal(LogLevel.Information, Assert.Single(log.Entries).Level);
        }
    }
}
