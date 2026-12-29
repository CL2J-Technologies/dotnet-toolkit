using Xunit;

namespace cl2j.Database.SqlServer.Maintenance.IntegrationTests
{
    [Collection(ServerCollection.Name)]
    public class StatisticsPassTests(ServerFixture server)
    {
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        private static async Task Stale(TestDatabase database, string table, int rows, int changed, string pad = "")
        {
            await database.Execute(
                $"CREATE TABLE {table} (id int NOT NULL CONSTRAINT pk_{table[4..]} PRIMARY KEY, v int NOT NULL{pad})",
                $"INSERT {table} (id, v) SELECT TOP ({rows}) ROW_NUMBER() OVER (ORDER BY (SELECT 1)), 1 FROM sys.all_columns a CROSS JOIN sys.all_columns b",
                $"UPDATE STATISTICS {table} WITH FULLSCAN",
                $"UPDATE {table} SET id = -id WHERE id <= {changed}");
        }

        [Fact]
        public async Task A_stale_statistic_is_refreshed_and_one_under_either_threshold_is_not()
        {
            var database = await server.CreateDatabase();
            await Stale(database, "dbo.stale", rows: 20000, changed: 500);
            //A key that changes counts twice: 80 modifications, under the 100.
            await Stale(database, "dbo.few", rows: 200, changed: 40);
            await Stale(database, "dbo.slight", rows: 100000, changed: 200);

            var report = await Passes.Maintenance(database.ConnectionString).UpdateStatistics(Token);

            Assert.Equal((MaintenancePassStatus.Completed, 3), (report.Status, report.Examined));
            var done = Assert.Single(report.Operations);
            Assert.Equal(("stale", "pk_stale", MaintenanceOutcome.Done), (done.Table, done.Name, done.Outcome));
            Assert.True(done.Measure >= 1);
            Assert.Equal(0, await Passes.Modifications(database, "dbo.stale"));
            Assert.True(await Passes.Modifications(database, "dbo.few") > 0);
            Assert.True(await Passes.Modifications(database, "dbo.slight") > 0);
        }

        [Theory]
        [InlineData(128, true)]
        [InlineData(1, false)]
        public async Task A_statistic_is_read_in_full_up_to_a_size_and_sampled_beyond(int fullScanMaxSizeMB, bool full)
        {
            var database = await server.CreateDatabase();
            await Stale(database, "dbo.sized", rows: 200000, changed: 5000, pad: ", pad char(200) NOT NULL DEFAULT ''");

            await Passes.Maintenance(database.ConnectionString, o => o.StatisticsFullScanMaxSizeMB = fullScanMaxSizeMB).UpdateStatistics(Token);

            var sampled = await database.Scalar<long>("SELECT p.rows_sampled FROM sys.stats s CROSS APPLY sys.dm_db_stats_properties(s.object_id, s.stats_id) p WHERE s.name = 'pk_sized'");
            Assert.Equal(full, sampled == 200000);
        }
    }
}
