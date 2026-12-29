using System.Data.Common;
using System.Transactions;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
using cl2j.Database.SqlServer;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     A bulk insert asks the server whether its connection is in a transaction only when it
    ///     could be: not on a connection the database has just opened, with none ambient.
    /// </summary>
    [Collection(SqlServerCollection.Name)]
    public sealed class BulkInsertRoundTripTests(SqlServerFixture fixture) : IAsyncLifetime
    {
        private readonly string name = "BulkTrips_" + Guid.NewGuid().ToString("N");
        private readonly CountingDatabase database = new(fixture.ConnectionString);

        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        public async ValueTask InitializeAsync() => await database.Table<TransactedRow>(name).CreateTable(Cancel);

        public async ValueTask DisposeAsync() => await database.Table<TransactedRow>(name).DropTableIfExists(Cancel);

        [Fact]
        public async Task A_connection_opened_for_the_call_is_not_asked_about_its_transaction()
        {
            var handedOver = await OnAConnectionHandedOver("handed over");

            await database.Table<TransactedRow>(name).BulkInsert([new TransactedRow { Id = "own" }], Cancel);

            Assert.Equal(handedOver - 1, database.RoundTrips);
        }

        [Fact]
        public async Task An_ambient_transaction_is_still_asked_about()
        {
            long handedOver;
            using (new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
                handedOver = await OnAConnectionHandedOver("handed over");

            using var scope = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled);
            await database.Table<TransactedRow>(name).BulkInsert([new TransactedRow { Id = "ambient" }], Cancel);

            Assert.Equal(handedOver, database.RoundTrips);
        }

        [Fact]
        public async Task A_session_is_still_asked_about()
        {
            var handedOver = await OnAConnectionHandedOver("handed over");

            await using var session = await database.OpenSession(Cancel);
            await session.Table<TransactedRow>(name).BulkInsert([new TransactedRow { Id = "session" }], Cancel);

            Assert.Equal(handedOver, database.RoundTrips);
        }

        //A connection of the caller, which may be in any state: the count to compare with.
        private async Task<long> OnAConnectionHandedOver(string id)
        {
            await using var connection = (SqlConnection)await fixture.OpenAsync();
            connection.StatisticsEnabled = true;

            await database.Use(connection).Table<TransactedRow>(name).BulkInsert([new TransactedRow { Id = id }], Cancel);

            return CountingDatabase.RoundTripsOf(connection);
        }

        private sealed class CountingDatabase(string connectionString)
            : SqlServerDatabase(connectionString, new DatabaseOptions(), NullLogger.Instance, new SqlServerCommandBuilder())
        {
            private SqlConnection? last;

            //Those of the last connection the database opened, which counts them once closed too.
            public long RoundTrips => RoundTripsOf(last!);

            public static long RoundTripsOf(SqlConnection connection) => (long)connection.RetrieveStatistics()["ServerRoundtrips"]!;

            protected override async Task<DbConnection> CreateConnection()
            {
                last = (SqlConnection)await base.CreateConnection();
                last.StatisticsEnabled = true;
                return last;
            }
        }
    }
}
