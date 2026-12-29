using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace cl2j.Database.SqlServer.Maintenance.IntegrationTests
{
    [Collection(ServerCollection.Name)]
    public class MaintenanceStoreTests(ServerFixture server)
    {
        //Every name holds a ']', which closes a quoted name unless it is doubled.
        private const string Table = "[s]]x].[t]]y]";
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        private static MaintenanceStore Store(TestDatabase database) => new(database.ConnectionString, TimeSpan.FromMinutes(2), NullLogger.Instance);

        private async Task<TestDatabase> SchemaWithBrackets()
        {
            var database = await server.CreateDatabase();
            await database.Execute("CREATE SCHEMA [s]]x]");
            await database.HalfEmptyTable(Table, "[pk]]z]");
            return database;
        }

        [Fact]
        public async Task The_statistics_come_with_their_modifications_and_the_size_of_their_table()
        {
            var database = await SchemaWithBrackets();
            await database.Execute($"UPDATE STATISTICS {Table} [pk]]z]", $"UPDATE {Table} SET filler = 'b' WHERE id <= 500",
                $"CREATE STATISTICS [st]]1] ON {Table} (filler) WITH NORECOMPUTE", $"UPDATE {Table} SET filler = 'c' WHERE id <= 300");

            var statistics = await Store(database).GetStatistics(Token);

            Assert.Equal(["pk]z", "st]1"], statistics.Select(s => s.Name).Order(StringComparer.Ordinal));
            var key = statistics.Single(s => s.Name == "pk]z");
            Assert.Equal(("s]x", "t]y"), (key.Schema, key.Table));
            Assert.Equal(2000, key.Rows);
            Assert.False(key.NoRecompute);
            Assert.InRange(key.Pages, 20, 200);
            var added = statistics.Single(s => s.Name == "st]1");
            Assert.True(added.NoRecompute);
            //The counter of the column, which the server keeps per column.
            Assert.True(added.Modifications > 0);
        }

        [Fact]
        public async Task The_statistics_that_cannot_be_updated_are_not_listed()
        {
            var database = await server.CreateDatabase();
            await database.Execute(
                "CREATE TABLE dbo.never (id int NOT NULL)", "CREATE STATISTICS st_never ON dbo.never (id)", "INSERT dbo.never VALUES (1)",
                "CREATE TABLE dbo.col (id int NOT NULL)", "CREATE CLUSTERED COLUMNSTORE INDEX ccs ON dbo.col", "INSERT dbo.col VALUES (1)",
                "CREATE TABLE dbo.disabled (id int NOT NULL, v int NOT NULL)", "INSERT dbo.disabled VALUES (1, 1)", "CREATE INDEX ix_off ON dbo.disabled (v)", "ALTER INDEX ix_off ON dbo.disabled DISABLE",
                "CREATE TABLE dbo.shut (id int NOT NULL CONSTRAINT pk_shut PRIMARY KEY, v int NOT NULL)", "INSERT dbo.shut VALUES (1, 1)", "CREATE STATISTICS st_shut ON dbo.shut (v)", "ALTER INDEX pk_shut ON dbo.shut DISABLE",
                $"ALTER DATABASE {database.Name} ADD FILEGROUP mo CONTAINS MEMORY_OPTIMIZED_DATA",
                $"ALTER DATABASE {database.Name} ADD FILE (NAME = 'mo', FILENAME = '/var/opt/mssql/data/{database.Name}_mo') TO FILEGROUP mo",
                "CREATE TABLE dbo.mem (id int NOT NULL PRIMARY KEY NONCLUSTERED, v int NOT NULL) WITH (MEMORY_OPTIMIZED = ON, DURABILITY = SCHEMA_ONLY)",
                "INSERT dbo.mem VALUES (1, 1)", "UPDATE STATISTICS dbo.mem");

            var statistics = await Store(database).GetStatistics(Token);

            Assert.Empty(statistics);
            Assert.Empty(await Store(database).GetIndexes(1, Token));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task An_update_resets_the_counter_and_reads_every_row_when_asked(bool fullScan)
        {
            var database = await server.CreateDatabase();
            await database.Execute(
                "CREATE TABLE dbo.t (v int NOT NULL, pad char(200) NOT NULL DEFAULT '')",
                "INSERT dbo.t (v) SELECT TOP (300000) ABS(CHECKSUM(NEWID())) FROM sys.all_columns a CROSS JOIN sys.all_columns b",
                "CREATE STATISTICS st ON dbo.t (v) WITH SAMPLE 10 PERCENT",
                "UPDATE dbo.t SET v = v + 1");
            var store = Store(database);
            var statistic = Assert.Single(await store.GetStatistics(Token), s => s.Name == "st");
            Assert.True(statistic.Modifications > 0);

            await store.UpdateStatistic(statistic, fullScan, Token);

            const string read = "FROM sys.stats s CROSS APPLY sys.dm_db_stats_properties(s.object_id, s.stats_id) p WHERE s.name = 'st'";
            Assert.Equal(0, await database.Scalar<long>("SELECT p.modification_counter " + read));
            var sampled = await database.Scalar<long>("SELECT p.rows_sampled " + read);
            Assert.Equal(fullScan, sampled == 300000);
        }

        [Fact]
        public async Task An_update_keeps_a_statistic_that_is_not_recomputed_that_way()
        {
            var database = await SchemaWithBrackets();
            await database.Execute($"CREATE STATISTICS [st]]1] ON {Table} (filler) WITH NORECOMPUTE", $"UPDATE {Table} SET filler = 'b'");
            var store = Store(database);
            var statistic = Assert.Single(await store.GetStatistics(Token), s => s.Name == "st]1");

            await store.UpdateStatistic(statistic, false, Token);
            await store.UpdateStatistic(statistic, true, Token);

            Assert.True(await database.Scalar<bool>("SELECT no_recompute FROM sys.stats WHERE name = 'st]1'"));
        }

        [Fact]
        public async Task The_indexes_are_the_rowstore_ones_of_the_size_asked_for()
        {
            var database = await SchemaWithBrackets();
            await database.HalfEmptyTable("dbo.small", "pk_small", rows: 10);
            await database.Execute(
                $"CREATE INDEX [ix]]70] ON {Table} (id) INCLUDE (filler) WITH (FILLFACTOR = 70)",
                $"CREATE INDEX ix_off ON {Table} (id) INCLUDE (filler)", $"ALTER INDEX ix_off ON {Table} DISABLE",
                $"CREATE INDEX ix_hypothetical ON {Table} (filler) WITH STATISTICS_ONLY = -1",
                $"CREATE NONCLUSTERED COLUMNSTORE INDEX ix_cs ON {Table} (id)",
                "CREATE TABLE dbo.heap (v char(400) NOT NULL)", "INSERT dbo.heap SELECT TOP (2000) 'a' FROM sys.all_columns",
                "CREATE TABLE dbo.kinds (id int NOT NULL CONSTRAINT pk_kinds PRIMARY KEY, x xml NULL, g geometry NULL, v int NOT NULL, c AS v * 2)",
                "INSERT dbo.kinds (id, x, g, v) SELECT TOP (2000) ROW_NUMBER() OVER (ORDER BY (SELECT 1)), '<a/>', geometry::Point(1, 1, 0), 1 FROM sys.all_columns",
                "CREATE PRIMARY XML INDEX ix_xml ON dbo.kinds (x)", "CREATE SPATIAL INDEX ix_spatial ON dbo.kinds (g) WITH (BOUNDING_BOX = (0, 0, 10, 10))",
                "CREATE INDEX ix_computed ON dbo.kinds (c)");
            var store = Store(database);

            var indexes = await store.GetIndexes(5, Token);

            Assert.Equal(["ix]70", "ix_computed", "pk]z", "pk_kinds"], indexes.Select(i => i.Name).Order(StringComparer.Ordinal));
            var own = indexes.Single(i => i.Name == "ix]70");
            Assert.Equal((70, "s]x", "t]y"), (own.FillFactor, own.Schema, own.Table));
            Assert.Equal(0, indexes.Single(i => i.Name == "pk]z").FillFactor);
            Assert.True(own.Pages >= 5);

            //Each of them can be measured and rebuilt online, XML, spatial and computed columns or not.
            foreach (var index in indexes)
            {
                Assert.NotNull(await store.Measure(index, Token));
                await store.RebuildIndex(index, 90, online: true, TimeSpan.FromMinutes(1), Token);
            }
        }

        [Fact]
        public async Task A_partitioned_index_is_weighed_over_all_its_partitions()
        {
            var database = await server.CreateDatabase();
            await database.Execute(
                "CREATE PARTITION FUNCTION pf (int) AS RANGE RIGHT FOR VALUES (1001, 4001)",
                "CREATE PARTITION SCHEME ps AS PARTITION pf ALL TO ([PRIMARY])",
                "CREATE TABLE dbo.part (id int NOT NULL, filler varchar(400) NOT NULL) ON ps(id)",
                "CREATE CLUSTERED INDEX cix ON dbo.part (id) ON ps(id)",
                "INSERT dbo.part SELECT TOP (2000) ROW_NUMBER() OVER (ORDER BY (SELECT 1)), REPLICATE('a', 400) FROM sys.all_columns",
                "UPDATE dbo.part SET filler = REPLICATE('a', 150) WHERE id > 1000");
            var store = Store(database);

            var index = Assert.Single(await store.GetIndexes(1, Token));
            var facts = await store.Measure(index, Token);

            //Both halves count: the pages of one partition are full, those of the other 40 percent.
            Assert.NotNull(facts);
            Assert.InRange(facts.FullnessPercent, 55, 85);
            Assert.InRange(facts.AverageRowBytes, 200, 400);
            Assert.True(index.Pages >= 100);

            await store.RebuildIndex(index, 100, online: true, TimeSpan.FromMinutes(1), Token);
            Assert.True((await store.Measure(index, Token))!.FullnessPercent > 90);
        }

        [Fact]
        public async Task An_index_that_is_gone_has_no_measure()
        {
            var database = await SchemaWithBrackets();
            var store = Store(database);
            var index = Assert.Single(await store.GetIndexes(1, Token));

            Assert.Null(await store.Measure(index with { Name = "gone" }, Token));
            Assert.Null(await store.Measure(index with { Table = "gone" }, Token));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task A_rebuild_fills_the_pages_to_the_fill_factor(bool online)
        {
            var database = await SchemaWithBrackets();
            var store = Store(database);
            var index = Assert.Single(await store.GetIndexes(1, Token));
            var before = (await store.Measure(index, Token))!.FullnessPercent;

            await store.RebuildIndex(index, 80, online, TimeSpan.FromMinutes(1), Token);

            Assert.InRange(before, 20, 60);
            Assert.InRange(await database.Fullness(Table), 70, 85);
            Assert.Equal(80, await database.Scalar<int>("SELECT fill_factor FROM sys.indexes WHERE name = 'pk]z'"));
        }

        [Fact]
        public async Task An_index_that_cannot_be_rebuilt_online_fails()
        {
            var database = await server.CreateDatabase();
            await database.Execute("CREATE TABLE dbo.old (id int NOT NULL CONSTRAINT pk_old PRIMARY KEY, b image NULL)", "INSERT dbo.old VALUES (1, 0x01)");
            var store = Store(database);
            var index = Assert.Single(await store.GetIndexes(1, Token));

            var error = await Assert.ThrowsAsync<SqlException>(() => store.RebuildIndex(index, 90, online: true, TimeSpan.FromMinutes(1), Token));

            Assert.Equal(2725, error.Number);
        }

        [Fact]
        public async Task An_offline_rebuild_gives_up_when_the_table_stays_locked()
        {
            var database = await SchemaWithBrackets();
            var store = Store(database);
            var index = Assert.Single(await store.GetIndexes(1, Token));
            await using var writer = await database.Open();
            await using var transaction = (SqlTransaction)await writer.BeginTransactionAsync(Token);
            await using (var command = new SqlCommand($"UPDATE {Table} SET filler = 'w' WHERE id = 1", writer, transaction))
                await command.ExecuteNonQueryAsync(Token);

            var error = await Assert.ThrowsAsync<SqlException>(() => store.RebuildIndex(index, 90, online: false, TimeSpan.FromSeconds(1), Token));

            //Lock request time out period exceeded.
            Assert.Equal(1222, error.Number);
        }

        [Fact]
        public async Task A_statement_longer_than_the_command_timeout_fails()
        {
            var database = await SchemaWithBrackets();
            await using var writer = await database.Open();
            await using var transaction = (SqlTransaction)await writer.BeginTransactionAsync(Token);
            await using (var command = new SqlCommand($"ALTER TABLE {Table} ADD extra int NULL", writer, transaction))
                await command.ExecuteNonQueryAsync(Token);

            var store = new MaintenanceStore(database.ConnectionString, TimeSpan.FromSeconds(2), NullLogger.Instance);

            var error = await Assert.ThrowsAsync<SqlException>(() => store.GetIndexes(1, Token));
            Assert.Equal(-2, error.Number);
        }

        [Fact]
        public async Task The_lock_is_held_by_one_at_a_time()
        {
            var database = await server.CreateDatabase();
            var store = Store(database);

            var first = await store.TryLock(Token);
            var second = await Store(database).TryLock(Token);

            Assert.NotNull(first);
            Assert.Null(second);
            await first.DisposeAsync();
            await using var third = await Store(database).TryLock(Token);
            Assert.NotNull(third);
        }

        [Fact]
        public async Task A_release_that_fails_does_not_throw_and_frees_the_lock()
        {
            var database = await server.CreateDatabase();
            var log = new RecordingLogger();
            var store = new MaintenanceStore(database.ConnectionString, TimeSpan.FromMinutes(1), log);
            var held = await store.TryLock(Token);
            Assert.NotNull(held);
            var session = await database.Scalar<int>("SELECT TOP (1) request_session_id FROM sys.dm_tran_locks WHERE resource_type = 'APPLICATION' AND resource_database_id = DB_ID()");
            await database.Execute($"KILL {session}");

            await held.DisposeAsync();

            Assert.Contains(log.Entries, e => e.Level == Microsoft.Extensions.Logging.LogLevel.Warning);
            await using var again = await store.TryLock(Token);
            Assert.NotNull(again);
        }
    }
}
