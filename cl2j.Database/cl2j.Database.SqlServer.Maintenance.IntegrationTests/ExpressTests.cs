using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace cl2j.Database.SqlServer.Maintenance.IntegrationTests
{
    public class ExpressTests(ExpressFixture server) : IClassFixture<ExpressFixture>
    {
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        private async Task<TestDatabase> HalfEmpty()
        {
            var database = await server.CreateDatabase();
            await database.HalfEmptyTable("dbo.t", "pk_t");
            await database.Execute("CREATE STATISTICS st ON dbo.t (filler)", "UPDATE dbo.t SET filler = 'b'");
            return database;
        }

        [Fact]
        public async Task A_rebuild_is_refused_before_the_lock_and_allowed_offline_when_asked()
        {
            var database = await HalfEmpty();
            var store = new MaintenanceStore(database.ConnectionString, TimeSpan.FromMinutes(1), NullLogger.Instance);
            var held = await store.TryLock(Token);

            var error = await Assert.ThrowsAsync<NotSupportedException>(() => Passes.Maintenance(database.ConnectionString).RebuildIndexes(Token));
            await held!.DisposeAsync();
            var report = await Passes.Maintenance(database.ConnectionString, o => o.AllowOfflineRebuild = true).RebuildIndexes(Token);

            Assert.Contains("AllowOfflineRebuild", error.Message, StringComparison.Ordinal);
            Assert.Equal([("t", "pk_t", MaintenanceOutcome.Done)], Passes.Outcomes(report));
            Assert.True(await database.Fullness("dbo.t") > 80);
        }

        [Fact]
        public async Task The_statistics_and_a_dry_run_need_nothing_more()
        {
            var database = await HalfEmpty();

            var looked = await Passes.Maintenance(database.ConnectionString, o => o.DryRun = true).RebuildIndexes(Token);
            var statistics = await Passes.Maintenance(database.ConnectionString).UpdateStatistics(Token);

            Assert.Equal([("t", "pk_t", MaintenanceOutcome.WouldDo)], Passes.Outcomes(looked));
            Assert.Equal([("t", "st", MaintenanceOutcome.Done)], Passes.Outcomes(statistics));
        }
    }
}
