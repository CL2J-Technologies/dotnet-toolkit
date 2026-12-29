using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cl2j.Database.SqlServer.Maintenance.IntegrationTests
{
    //What the tests of the passes share.
    internal static class Passes
    {
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        //Registered as an application does, with limits a test database can reach.
        public static ISqlServerMaintenance Maintenance(string connectionString, Action<SqlServerMaintenanceOptions>? configure = null, Action<IServiceCollection>? register = null)
        {
            var services = new ServiceCollection();
            register?.Invoke(services);
            services.AddSqlServerMaintenance(o =>
            {
                o.ConnectionString = connectionString;
                o.IndexMinPages = 10;
                o.StatisticsMinModifications = 100;
                configure?.Invoke(o);
            });
            return services.BuildServiceProvider().GetRequiredService<ISqlServerMaintenance>();
        }

        public static (string Table, string? Name, MaintenanceOutcome Outcome)[] Outcomes(MaintenanceReport report)
            => [.. report.Operations.Select(o => (o.Table, o.Name, o.Outcome)).OrderBy(o => o.Table, StringComparer.Ordinal).ThenBy(o => o.Name, StringComparer.Ordinal)];

        public static Task<long> Modifications(TestDatabase database, string table)
            => database.Scalar<long>($"SELECT SUM(p.modification_counter) FROM sys.stats s CROSS APPLY sys.dm_db_stats_properties(s.object_id, s.stats_id) p WHERE s.object_id = OBJECT_ID('{table}')");

        public static Task<int> RebuildsRunning(TestDatabase database)
            => database.Scalar<int>("SELECT COUNT(*) FROM sys.dm_exec_requests WHERE database_id = DB_ID() AND command LIKE 'ALTER%'");

        public static async Task WaitForARebuild(TestDatabase database)
        {
            for (var attempt = 0; attempt < 300; attempt++)
            {
                if (await RebuildsRunning(database) > 0)
                    return;
                await Task.Delay(100, Token);
            }
            Assert.Fail("No rebuild started.");
        }

        //A long read: it lets other reads go, and keeps a rebuild from ending.
        public static async Task<LongRead> ReadFor(TestDatabase database, string table)
        {
            var connection = await database.Open();
            var transaction = (SqlTransaction)await connection.BeginTransactionAsync(Token);
            await using var command = new SqlCommand($"SELECT TOP (1) * FROM {table} WITH (TABLOCK, HOLDLOCK)", connection, transaction);
            await command.ExecuteScalarAsync(Token);
            return new LongRead(connection, transaction);
        }

        public sealed class LongRead(SqlConnection connection, SqlTransaction transaction) : IAsyncDisposable
        {
            private bool ended;

            public async ValueTask DisposeAsync()
            {
                if (ended)
                    return;
                ended = true;
                await transaction.DisposeAsync();
                await connection.DisposeAsync();
            }
        }
    }
}
