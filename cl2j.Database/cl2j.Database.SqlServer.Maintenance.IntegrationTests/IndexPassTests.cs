using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace cl2j.Database.SqlServer.Maintenance.IntegrationTests
{
    [Collection(ServerCollection.Name)]
    public class IndexPassTests(ServerFixture server)
    {
        private const MaintenanceOutcome Done = MaintenanceOutcome.Done;
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        private async Task<TestDatabase> HalfEmpty(params string[] tables)
        {
            var database = await server.CreateDatabase();
            foreach (var table in tables)
                await database.HalfEmptyTable("dbo." + table, "pk_" + table);
            return database;
        }

        [Fact]
        public async Task A_half_empty_index_is_rebuilt_and_the_ones_to_leave_are_left()
        {
            var database = await HalfEmpty("half");
            await database.HalfEmptyTable("dbo.large", "pk_large", rows: 20000);
            await database.HalfEmptyTable("dbo.small", "pk_small", rows: 50);
            await database.Execute(
                "CREATE INDEX ix_off ON dbo.half (filler)", "ALTER INDEX ix_off ON dbo.half DISABLE",
                "CREATE TABLE dbo.heap (v char(400) NOT NULL)", "INSERT dbo.heap SELECT TOP (2000) 'a' FROM sys.all_columns", "DELETE TOP (1000) FROM dbo.heap",
                "CREATE TABLE dbo.col (v int NOT NULL)", "CREATE CLUSTERED COLUMNSTORE INDEX ccs ON dbo.col", "INSERT dbo.col SELECT TOP (2000) 1 FROM sys.all_columns");

            var report = await Passes.Maintenance(database.ConnectionString, o => o.IndexMaxSizeMB = 4).RebuildIndexes(Token);

            Assert.Equal([("half", "pk_half", Done), ("large", "pk_large", MaintenanceOutcome.TooLarge)], Passes.Outcomes(report));
            Assert.True(await database.Fullness("dbo.half") > 80);
            Assert.True(await database.Fullness("dbo.large") < 60);
        }

        [Fact]
        public async Task A_partitioned_index_is_rebuilt_in_all_its_partitions()
        {
            var database = await server.CreateDatabase();
            await database.Execute(
                "CREATE PARTITION FUNCTION pf (int) AS RANGE RIGHT FOR VALUES (1001)",
                "CREATE PARTITION SCHEME ps AS PARTITION pf ALL TO ([PRIMARY])",
                "CREATE TABLE dbo.part (id int NOT NULL, filler varchar(400) NOT NULL) ON ps(id)",
                "CREATE CLUSTERED INDEX cix ON dbo.part (id) ON ps(id)",
                "INSERT dbo.part SELECT TOP (2000) ROW_NUMBER() OVER (ORDER BY (SELECT 1)), REPLICATE('a', 400) FROM sys.all_columns",
                "UPDATE dbo.part SET filler = REPLICATE('a', 150)");

            var report = await Passes.Maintenance(database.ConnectionString).RebuildIndexes(Token);

            Assert.Equal([("part", "cix", Done)], Passes.Outcomes(report));
            Assert.True(await database.Scalar<double>("SELECT MIN(avg_page_space_used_in_percent) FROM sys.dm_db_index_physical_stats(DB_ID(), OBJECT_ID('dbo.part'), 1, NULL, 'DETAILED') WHERE index_level = 0 AND page_count > 5") > 75);
        }

        [Fact]
        public async Task A_second_pass_on_wide_rows_and_on_a_fill_factor_of_its_own_rebuilds_nothing()
        {
            var database = await server.CreateDatabase();
            await database.Execute(
                //Two rows of 3,000 bytes fill 74 percent of a page: the fill factor cannot be reached.
                "CREATE TABLE dbo.wide (id int NOT NULL CONSTRAINT pk_wide PRIMARY KEY, filler varchar(7000) NOT NULL)",
                "INSERT dbo.wide SELECT TOP (200) ROW_NUMBER() OVER (ORDER BY (SELECT 1)), REPLICATE(CONVERT(varchar(max), 'a'), 7000) FROM sys.all_columns",
                "UPDATE dbo.wide SET filler = REPLICATE(CONVERT(varchar(max), 'a'), 3000)",
                "CREATE TABLE dbo.own (id int NOT NULL, filler varchar(200) NOT NULL)",
                "INSERT dbo.own SELECT TOP (4000) ROW_NUMBER() OVER (ORDER BY (SELECT 1)), REPLICATE('a', 200) FROM sys.all_columns a CROSS JOIN sys.all_columns b",
                "CREATE CLUSTERED INDEX cix ON dbo.own (id) WITH (FILLFACTOR = 60)",
                "UPDATE dbo.own SET filler = REPLICATE('a', 90)");
            var maintenance = Passes.Maintenance(database.ConnectionString);

            var first = await maintenance.RebuildIndexes(Token);
            var second = await maintenance.RebuildIndexes(Token);

            Assert.Equal([("own", "cix", Done), ("wide", "pk_wide", Done)], Passes.Outcomes(first));
            Assert.InRange(await database.Fullness("dbo.wide"), 70, 76);
            Assert.InRange(await database.Fullness("dbo.own"), 50, 62);
            Assert.Empty(second.Operations);
            Assert.Equal(2, second.Examined);
        }

        [Theory]
        //Rows of 500 to 6,500 bytes in no order.
        [InlineData(3000, "500 + CONVERT(int, SUBSTRING(HASHBYTES('MD5', CONVERT(varchar(10), id)), 1, 3)) % 6000")]
        //One row of 7,000 bytes for 39 of 100 bytes: each long one ends the page before it early.
        [InlineData(8000, "CASE WHEN id % 40 = 0 THEN 7000 ELSE 100 END")]
        public async Task A_second_pass_on_rows_of_varying_width_rebuilds_nothing(int rows, string width)
        {
            var database = await server.CreateDatabase();
            await database.Execute(
                "CREATE TABLE dbo.mixed (id int NOT NULL CONSTRAINT pk_mixed PRIMARY KEY, filler varchar(7000) NOT NULL)",
                $"INSERT dbo.mixed SELECT TOP ({rows}) ROW_NUMBER() OVER (ORDER BY (SELECT 1)), REPLICATE(CONVERT(varchar(max), 'a'), 7000) FROM sys.all_columns a CROSS JOIN sys.all_columns b",
                //Every row had a page of its own: the rows shrink where they are, and the first pass has work to do.
                $"UPDATE dbo.mixed SET filler = REPLICATE(CONVERT(varchar(max), 'a'), {width})");
            var maintenance = Passes.Maintenance(database.ConnectionString);

            var first = await maintenance.RebuildIndexes(Token);
            var reached = await database.Fullness("dbo.mixed");
            var second = await maintenance.RebuildIndexes(Token);

            Assert.Equal([("mixed", "pk_mixed", Done)], Passes.Outcomes(first));
            //Under the 74 percent that rows of one width would be held to.
            Assert.InRange(reached, 55, 74);
            Assert.Empty(second.Operations);
        }

        [Theory]
        [InlineData(1024)]
        [InlineData(1)]
        public async Task A_statistic_that_is_not_recomputed_or_is_incremental_stays_so(int fullScanMaxSizeMB)
        {
            var database = await server.CreateDatabase();
            await database.Execute(
                "CREATE PARTITION FUNCTION pf (int) AS RANGE RIGHT FOR VALUES (1001)",
                "CREATE PARTITION SCHEME ps AS PARTITION pf ALL TO ([PRIMARY])",
                "CREATE TABLE dbo.part (id int NOT NULL, v int NOT NULL DEFAULT 0, filler varchar(400) NOT NULL) ON ps(id)",
                "CREATE CLUSTERED INDEX cix ON dbo.part (id) WITH (STATISTICS_INCREMENTAL = ON) ON ps(id)",
                "INSERT dbo.part (id, filler) SELECT TOP (8000) ROW_NUMBER() OVER (ORDER BY (SELECT 1)), REPLICATE('a', 400) FROM sys.all_columns a CROSS JOIN sys.all_columns b",
                "CREATE STATISTICS by_value ON dbo.part (v) WITH INCREMENTAL = ON",
                "CREATE STATISTICS frozen ON dbo.part (filler) WITH NORECOMPUTE",
                "CREATE TABLE dbo.kept (id int NOT NULL, filler varchar(400) NOT NULL)",
                "CREATE CLUSTERED INDEX cix ON dbo.kept (id) WITH (STATISTICS_NORECOMPUTE = ON)",
                "INSERT dbo.kept SELECT TOP (2000) ROW_NUMBER() OVER (ORDER BY (SELECT 1)), REPLICATE('a', 400) FROM sys.all_columns",
                "UPDATE STATISTICS dbo.part cix WITH FULLSCAN, INCREMENTAL = ON",
                "UPDATE dbo.part SET filler = REPLICATE('a', 150), v = id",
                "UPDATE dbo.kept SET filler = REPLICATE('a', 150)");
            const string settings = "SELECT STRING_AGG(CONCAT(OBJECT_NAME(object_id), '.', name, ':', no_recompute, is_incremental), ' ') WITHIN GROUP (ORDER BY OBJECT_NAME(object_id), name) FROM sys.stats WHERE auto_created = 0 AND OBJECTPROPERTY(object_id, 'IsUserTable') = 1";
            var before = await database.Scalar<string>(settings);
            Assert.Equal("kept.cix:10 part.by_value:01 part.cix:01 part.frozen:10", before);
            var maintenance = Passes.Maintenance(database.ConnectionString, o => o.StatisticsFullScanMaxSizeMB = fullScanMaxSizeMB);

            var rebuilt = await maintenance.RebuildIndexes(Token);
            var afterRebuild = await database.Scalar<string>(settings);
            await database.Execute("UPDATE dbo.part SET id = id + 1, v = v + 1, filler = REPLICATE('b', 150)", "UPDATE dbo.kept SET id = id + 1, filler = REPLICATE('b', 150)");
            var updated = await maintenance.UpdateStatistics(Token);

            Assert.All(rebuilt.Operations.Concat(updated.Operations), o => Assert.Equal((Done, null), (o.Outcome, o.Error?.Message)));
            Assert.Equal((2, 4), (rebuilt.Operations.Count, updated.Operations.Count));
            Assert.Equal(before, afterRebuild);
            Assert.Equal(before, await database.Scalar<string>(settings));
        }

        [Fact]
        public async Task A_rebuild_behind_a_long_read_gives_up_and_other_reads_go_on()
        {
            var database = await HalfEmpty("t");
            await using var read = await Passes.ReadFor(database, "dbo.t");
            //A minute, the shortest the server waits at low priority.
            var rebuild = Passes.Maintenance(database.ConnectionString, o => o.IndexLockWait = TimeSpan.FromSeconds(1)).RebuildIndexes(Token);
            await Passes.WaitForARebuild(database);
            await Task.Delay(1000, Token);

            var rows = await database.Scalar<int>("SET LOCK_TIMEOUT 5000; SELECT COUNT(*) FROM dbo.t");
            Assert.False(rebuild.IsCompleted);
            var report = await rebuild;

            Assert.Equal(2000, rows);
            var failed = Assert.Single(report.Operations);
            Assert.Equal(MaintenanceOutcome.Failed, failed.Outcome);
            //The error first: it tells the server giving up (1222) from anything else that ends the statement.
            Assert.Equal(1222, Assert.IsType<SqlException>(failed.Error).Number);
            //Longer than the 30 seconds SqlClient gives a command by default. The server is asked for a
            //minute; one CI run ended after 42 seconds, with an error this test did not show then.
            Assert.InRange(failed.Duration, TimeSpan.FromSeconds(31), TimeSpan.FromMinutes(3));
            Assert.True(await database.Fullness("dbo.t") < 60);
        }

        [Fact]
        public async Task A_dry_run_reports_everything_and_changes_nothing()
        {
            var database = await HalfEmpty("t");
            await database.Execute("CREATE STATISTICS st ON dbo.t (filler)", "UPDATE dbo.t SET filler = 'b'");
            var maintenance = Passes.Maintenance(database.ConnectionString, o => o.DryRun = true);

            var statistics = await maintenance.UpdateStatistics(Token);
            var indexes = await maintenance.RebuildIndexes(Token);

            Assert.Equal([("t", "st", MaintenanceOutcome.WouldDo)], Passes.Outcomes(statistics));
            Assert.Equal([("t", "pk_t", MaintenanceOutcome.WouldDo)], Passes.Outcomes(indexes));
            Assert.True(await Passes.Modifications(database, "dbo.t") > 0);
            Assert.True(await database.Fullness("dbo.t") < 60);
        }

        [Fact]
        public async Task The_recommended_login_does_both_operations()
        {
            var database = await HalfEmpty("t");
            await database.Execute("CREATE STATISTICS st ON dbo.t (filler)", "UPDATE dbo.t SET filler = 'b'");
            var maintenance = Passes.Maintenance(await database.Login("ALTER ROLE db_ddladmin ADD MEMBER {0}", "GRANT VIEW DATABASE STATE TO {0}"));

            Assert.Equal([("t", "st", Done)], Passes.Outcomes(await maintenance.UpdateStatistics(Token)));
            Assert.Equal([("t", "pk_t", Done)], Passes.Outcomes(await maintenance.RebuildIndexes(Token)));
        }

        [Theory]
        [InlineData("GRANT ALTER ON dbo.a TO {0}; GRANT ALTER ON dbo.b TO {0}; GRANT VIEW DEFINITION TO {0}")]
        [InlineData("GRANT ALTER, SELECT ON dbo.a TO {0}")]
        public async Task A_login_without_the_rights_or_that_does_not_see_every_table_throws(string grants)
        {
            var database = await HalfEmpty("a", "b");
            var maintenance = Passes.Maintenance(await database.Login(grants, "GRANT VIEW DATABASE STATE TO {0}"));

            await Assert.ThrowsAsync<InvalidOperationException>(() => maintenance.UpdateStatistics(Token));
            await Assert.ThrowsAsync<InvalidOperationException>(() => maintenance.RebuildIndexes(Token));
        }

        [Fact]
        public async Task A_table_without_the_rights_is_reported_and_the_others_are_maintained()
        {
            var database = await HalfEmpty("a", "b");
            var maintenance = Passes.Maintenance(await database.Login(
                "GRANT ALTER, SELECT ON dbo.a TO {0}", "GRANT SELECT ON dbo.b TO {0}", "GRANT VIEW DEFINITION TO {0}", "GRANT VIEW DATABASE STATE TO {0}"));

            var report = await maintenance.RebuildIndexes(Token);

            Assert.Equal([("a", "pk_a", Done), ("b", null, MaintenanceOutcome.NotPermitted)], Passes.Outcomes(report));
        }

        [Fact]
        public async Task Of_two_passes_at_once_one_works_and_the_other_says_so()
        {
            var database = await HalfEmpty("t");
            var maintenance = Passes.Maintenance(database.ConnectionString);
            await using var read = await Passes.ReadFor(database, "dbo.t");
            var first = maintenance.RebuildIndexes(Token);
            await Passes.WaitForARebuild(database);

            var second = await maintenance.UpdateStatistics(Token);
            await read.DisposeAsync();

            Assert.Equal(MaintenancePassStatus.AlreadyRunning, second.Status);
            Assert.Equal([("t", "pk_t", Done)], Passes.Outcomes(await first));
            Assert.Equal(MaintenancePassStatus.Completed, (await maintenance.RebuildIndexes(Token)).Status);
        }

        [Fact]
        public async Task A_cancelled_pass_stops_the_statement_on_the_server_and_frees_the_lock()
        {
            var database = await HalfEmpty("t");
            var maintenance = Passes.Maintenance(database.ConnectionString);
            await using var read = await Passes.ReadFor(database, "dbo.t");
            using var caller = CancellationTokenSource.CreateLinkedTokenSource(Token);
            var rebuild = maintenance.RebuildIndexes(caller.Token);
            await Passes.WaitForARebuild(database);

            await caller.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rebuild);

            Assert.Equal(0, await Passes.RebuildsRunning(database));
            await read.DisposeAsync();
            Assert.Equal([("t", "pk_t", Done)], Passes.Outcomes(await maintenance.RebuildIndexes(Token)));
        }

        [Fact]
        public async Task A_statement_cut_at_the_deadline_and_the_rest_are_left_for_the_next_pass()
        {
            var database = await HalfEmpty("a", "b");
            //The emptiest is rebuilt first.
            await database.Execute("UPDATE dbo.a SET filler = 'a'");
            await using var read = await Passes.ReadFor(database, "dbo.a");

            var report = await Passes.Maintenance(database.ConnectionString, o =>
            {
                o.TimeBudget = TimeSpan.FromSeconds(10);
                o.IndexLockWait = TimeSpan.FromSeconds(1);
            }).RebuildIndexes(Token);

            Assert.Equal(MaintenancePassStatus.TimeBudgetReached, report.Status);
            Assert.Equal([("a", "pk_a", MaintenanceOutcome.LeftForNextPass), ("b", "pk_b", MaintenanceOutcome.LeftForNextPass)], Passes.Outcomes(report));
            Assert.InRange(report.Duration, TimeSpan.FromSeconds(9), TimeSpan.FromSeconds(40));
            Assert.Equal(0, await Passes.RebuildsRunning(database));
            Assert.True(await database.Fullness("dbo.b") < 60);
        }

        [Fact]
        public async Task One_index_that_fails_does_not_stop_the_pass()
        {
            var database = await HalfEmpty("good");
            await database.Execute(
                "CREATE TABLE dbo.old (id int NOT NULL CONSTRAINT pk_old PRIMARY KEY, filler varchar(400) NOT NULL, b image NULL)",
                "INSERT dbo.old (id, filler) SELECT TOP (2000) ROW_NUMBER() OVER (ORDER BY (SELECT 1)), REPLICATE('a', 400) FROM sys.all_columns",
                "UPDATE dbo.old SET filler = 'a'");

            var report = await Passes.Maintenance(database.ConnectionString).RebuildIndexes(Token);

            Assert.Equal([("good", "pk_good", Done), ("old", "pk_old", MaintenanceOutcome.Failed)], Passes.Outcomes(report));
            Assert.NotNull(report.Operations.Single(o => o.Table == "old").Error);
            //The lock is free after a failure.
            Assert.Equal(MaintenancePassStatus.Completed, (await Passes.Maintenance(database.ConnectionString).RebuildIndexes(Token)).Status);
        }

        [Fact]
        public async Task A_database_that_cannot_be_reached_throws()
        {
            var maintenance = Passes.Maintenance("Server=127.0.0.1,1;Database=none;User Id=u;Password=Test-Passw0rd!;Connect Timeout=2;TrustServerCertificate=true");

            var error = await Assert.ThrowsAnyAsync<Exception>(() => maintenance.UpdateStatistics(Token));

            Assert.IsNotType<OperationCanceledException>(error, exactMatch: false);
        }

        [Fact]
        public async Task Names_with_a_bracket_are_maintained()
        {
            var database = await server.CreateDatabase();
            await database.Execute("CREATE SCHEMA [s]]x]");
            await database.HalfEmptyTable("[s]]x].[t]]y]", "[pk]]z]");
            await database.Execute("CREATE STATISTICS [st]]1] ON [s]]x].[t]]y] (filler)", "UPDATE [s]]x].[t]]y] SET filler = 'b'");
            var maintenance = Passes.Maintenance(database.ConnectionString);

            Assert.Equal([("t]y", "st]1", Done)], Passes.Outcomes(await maintenance.UpdateStatistics(Token)));
            Assert.Equal([("t]y", "pk]z", Done)], Passes.Outcomes(await maintenance.RebuildIndexes(Token)));
        }

        [Fact]
        public async Task A_database_with_no_table_or_nothing_due_is_a_completed_pass()
        {
            var database = await server.CreateDatabase();
            var maintenance = Passes.Maintenance(database.ConnectionString);

            var empty = new[] { await maintenance.UpdateStatistics(Token), await maintenance.RebuildIndexes(Token) };
            await database.Execute("CREATE TABLE dbo.full_one (id int NOT NULL PRIMARY KEY, filler char(400) NOT NULL)",
                "INSERT dbo.full_one SELECT TOP (2000) ROW_NUMBER() OVER (ORDER BY (SELECT 1)), 'a' FROM sys.all_columns");
            var full = new[] { await maintenance.UpdateStatistics(Token), await maintenance.RebuildIndexes(Token) };

            Assert.All([.. empty, .. full], report =>
            {
                Assert.Equal(MaintenancePassStatus.Completed, report.Status);
                Assert.Empty(report.Operations);
            });
        }

        [Fact]
        public async Task Computed_XML_spatial_and_memory_optimized_tables_never_fail()
        {
            var database = await HalfEmpty("plain");
            await database.Execute(
                "CREATE TABLE dbo.kinds (id int NOT NULL CONSTRAINT pk_kinds PRIMARY KEY, x xml NULL, g geometry NULL, filler varchar(400) NOT NULL, c AS LEN(filler))",
                "INSERT dbo.kinds (id, x, g, filler) SELECT TOP (20000) ROW_NUMBER() OVER (ORDER BY (SELECT 1)), '<a/>', geometry::Point(1, 1, 0), REPLICATE('a', 400) FROM sys.all_columns a CROSS JOIN sys.all_columns b",
                "CREATE PRIMARY XML INDEX ix_xml ON dbo.kinds (x)", "CREATE SPATIAL INDEX ix_spatial ON dbo.kinds (g) WITH (BOUNDING_BOX = (0, 0, 10, 10))",
                "CREATE INDEX ix_computed ON dbo.kinds (c)", "UPDATE STATISTICS dbo.kinds", "UPDATE dbo.kinds SET filler = 'b'",
                $"ALTER DATABASE {database.Name} ADD FILEGROUP mo CONTAINS MEMORY_OPTIMIZED_DATA",
                $"ALTER DATABASE {database.Name} ADD FILE (NAME = 'mo', FILENAME = '/var/opt/mssql/data/{database.Name}_mo') TO FILEGROUP mo",
                "CREATE TABLE dbo.mem (id int NOT NULL PRIMARY KEY NONCLUSTERED, v int NOT NULL) WITH (MEMORY_OPTIMIZED = ON, DURABILITY = SCHEMA_ONLY)",
                "INSERT dbo.mem SELECT TOP (2000) ROW_NUMBER() OVER (ORDER BY (SELECT 1)), 1 FROM sys.all_columns");
            var maintenance = Passes.Maintenance(database.ConnectionString);

            var statistics = await maintenance.UpdateStatistics(Token);
            var indexes = await maintenance.RebuildIndexes(Token);
            var again = await maintenance.RebuildIndexes(Token);

            Assert.NotEmpty(statistics.Operations);
            Assert.NotEmpty(indexes.Operations);
            Assert.All([.. statistics.Operations, .. indexes.Operations], o =>
            {
                Assert.Equal(Done, o.Outcome);
                Assert.NotEqual("mem", o.Table);
            });
            //Again, and no error. A table this small can stay due: a parallel rebuild leaves a part-filled
            //page per thread, which only an index as large as the default IndexMinPages makes negligible.
            Assert.All(again.Operations, o => Assert.Equal(Done, o.Outcome));
        }

        [Fact]
        public async Task A_read_only_database_gives_one_clear_error_and_can_still_be_looked_at()
        {
            var database = await HalfEmpty("t");
            await database.Execute($"ALTER DATABASE {database.Name} SET READ_ONLY WITH ROLLBACK IMMEDIATE");

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Passes.Maintenance(database.ConnectionString).RebuildIndexes(Token));
            var looked = await Passes.Maintenance(database.ConnectionString, o => o.DryRun = true).RebuildIndexes(Token);

            Assert.Contains("read-only", error.Message, StringComparison.Ordinal);
            Assert.Equal([("t", "pk_t", MaintenanceOutcome.WouldDo)], Passes.Outcomes(looked));
        }

        [Theory]
        [InlineData("statistics")]
        [InlineData("indexes")]
        [InlineData("measures")]
        public async Task A_table_dropped_before_its_turn_is_a_failure_and_the_pass_goes_on(string after)
        {
            var database = await HalfEmpty("a", "b");
            await database.Execute("CREATE STATISTICS st ON dbo.a (filler)", "CREATE STATISTICS st ON dbo.b (filler)", "UPDATE dbo.a SET filler = 'a'", "UPDATE dbo.b SET filler = 'a'");
            var options = new SqlServerMaintenanceOptions { ConnectionString = database.ConnectionString, IndexMinPages = 10, StatisticsMinModifications = 100 };
            var store = new DroppingStore(new MaintenanceStore(database.ConnectionString, TimeSpan.FromMinutes(2), NullLogger.Instance), after, () => database.Execute("DROP TABLE dbo.a"));
            var maintenance = new SqlServerMaintenance(options, store, TimeProvider.System, NullLogger.Instance);

            var report = after == "statistics" ? await maintenance.UpdateStatistics(Token) : await maintenance.RebuildIndexes(Token);

            var name = after == "statistics" ? "st" : null;
            Assert.Equal([("a", name ?? "pk_a", MaintenanceOutcome.Failed), ("b", name ?? "pk_b", Done)], Passes.Outcomes(report));
        }

        [Fact]
        public async Task The_clock_and_the_logger_of_the_application_are_used()
        {
            var database = await HalfEmpty("t");
            var log = new RecordingLogger();

            var report = await Passes.Maintenance(database.ConnectionString, register: services => services
                .AddSingleton<TimeProvider>(new StoppedClock())
                .AddSingleton<ILoggerFactory>(new OneLogger(log))).RebuildIndexes(Token);

            Assert.Equal(TimeSpan.Zero, report.Duration);
            Assert.Contains(log.Entries, e => e.Level == LogLevel.Information && e.Message.Contains("[pk_t]", StringComparison.Ordinal));
        }

        private sealed class StoppedClock : TimeProvider
        {
            public override long GetTimestamp() => 0;
        }

        private sealed class OneLogger(ILogger logger) : ILoggerFactory
        {
            public ILogger CreateLogger(string categoryName) => logger;
            public void AddProvider(ILoggerProvider provider) { }
            public void Dispose() { }
        }

        //The store of the package, with something happening between two of its answers.
        private sealed class DroppingStore(MaintenanceStore store, string after, Func<Task> drop) : IMaintenanceStore
        {
            public Task<IAsyncDisposable?> TryLock(CancellationToken cancellationToken) => store.TryLock(cancellationToken);

            public Task<Rights> GetRights(CancellationToken cancellationToken) => store.GetRights(cancellationToken);

            public async Task<IReadOnlyList<StatisticFacts>> GetStatistics(CancellationToken cancellationToken)
            {
                var statistics = await store.GetStatistics(cancellationToken);
                if (after == "statistics")
                    await drop();
                return statistics;
            }

            public async Task<IReadOnlyList<IndexSize>> GetIndexes(long minPages, CancellationToken cancellationToken)
            {
                var indexes = await store.GetIndexes(minPages, cancellationToken);
                if (after == "indexes")
                    await drop();
                return indexes;
            }

            public async Task<IndexFacts?> Measure(IndexSize index, CancellationToken cancellationToken)
            {
                var facts = await store.Measure(index, cancellationToken);
                if (after == "measures" && index.Table == "a")
                    measured = true;
                return facts;
            }

            private bool measured;

            public Task UpdateStatistic(StatisticFacts statistic, bool fullScan, CancellationToken cancellationToken)
                => store.UpdateStatistic(statistic, fullScan, cancellationToken);

            public async Task RebuildIndex(IndexSize index, int fillFactor, bool online, TimeSpan lockWait, CancellationToken cancellationToken)
            {
                if (measured && index.Table == "a")
                    await drop();
                await store.RebuildIndex(index, fillFactor, online, lockWait, cancellationToken);
            }
        }
    }
}
