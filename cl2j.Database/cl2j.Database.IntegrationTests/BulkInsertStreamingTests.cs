using System.Data;
using System.Transactions;
using Microsoft.Data.SqlClient;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>SQL Server's run of the shared <see cref="BulkInsertStreamingTestsBase"/>.</summary>
    [Collection(SqlServerCollection.Name)]
    public class BulkInsertStreamingTests(SqlServerFixture fixture) : BulkInsertStreamingTestsBase(fixture)
    {
        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        private static StreamedRow[] Rows() => [new() { Id = "1" }, new() { Id = "2" }, new() { Id = "3" }];

        private async Task<int> Stored()
        {
            await using var connection = await OpenAsync();
            var session = fixture.Database.Use(connection);
            return (await session.Table<StreamedRow>().Query((object?)null, Cancel)).Count;
        }

        [Fact]
        public async Task A_bulk_insert_of_no_row_sends_nothing_to_the_server()
        {
            await using var connection = (SqlConnection)await OpenAsync();
            var session = fixture.Database.Use(connection);
            connection.StatisticsEnabled = true;
            long RoundTrips() => (long)connection.RetrieveStatistics()["ServerRoundtrips"]!;

            await session.Table<StreamedRow>().BulkInsert(Array.Empty<StreamedRow>(), Cancel);
            //A copy that had begun would have asked for the columns of its table, and found none.
            await session.Table<StreamedRow>("NoSuchTable").BulkInsert(Array.Empty<StreamedRow>(), Cancel);
            Assert.Equal(0, RoundTrips());

            //What the count sees of a bulk insert that has something to write.
            await session.Table<StreamedRow>().BulkInsert(Rows(), Cancel);
            Assert.NotEqual(0, RoundTrips());
        }

        //The copy has begun a transaction of its own, which the command of the source does not have.
        [Fact]
        public async Task A_source_cannot_query_the_connection_without_the_transaction_the_copy_began()
        {
            var (failure, state, _) = await BulkInsertFromASourceQueryingItsConnection(inACallersTransaction: false);

            Assert.IsType<InvalidOperationException>(failure);
            Assert.Contains("requires the command to have a transaction", failure.Message, StringComparison.Ordinal);
            Assert.Equal(ConnectionState.Open, state);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task A_bulk_insert_on_a_connection_opened_in_a_transaction_scope_is_part_of_it(bool complete)
        {
            using (var scope = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
            {
                await using var connection = await OpenAsync();
                var session = fixture.Database.Use(connection);
                await session.Table<StreamedRow>().BulkInsert(Rows(), Cancel);

                if (complete)
                    scope.Complete();
            }

            Assert.Equal(complete ? 3 : 0, await Stored());
        }

        public enum Interruption
        {
            Cancellation,
            SourceFailure,
            DuplicateKey,
        }

        //A copy with a transaction of its own, nested in one of the connection, would roll both back:
        //what is written afterwards would then be committed on its own, whatever becomes of the scope.
        [Theory]
        [InlineData(Interruption.Cancellation)]
        [InlineData(Interruption.SourceFailure)]
        [InlineData(Interruption.DuplicateKey)]
        public async Task What_follows_a_bulk_insert_that_stopped_in_a_transaction_of_the_connection_is_still_part_of_it(Interruption stop)
        {
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
            IEnumerable<StreamedRow> Stopping()
            {
                for (var i = 0; i < 2500; ++i)
                    yield return new StreamedRow { Id = stop == Interruption.DuplicateKey && i == 2000 ? "0" : $"{i}" };

                if (stop == Interruption.SourceFailure)
                    throw new InvalidDataException("lost");
                if (stop == Interruption.Cancellation)
                    cancellation.Cancel();

                yield return new StreamedRow { Id = "last" };
            }

            await using (var connection = await OpenAsync())
            {
                using var transaction = new CommittableTransaction();
                connection.EnlistTransaction(transaction);

                await fixture.Database.Use(connection).Table<StreamedRow>().BulkInsert([new StreamedRow { Id = "before" }], Cancel);
                Assert.NotNull(await Record.ExceptionAsync(() => fixture.Database.Use(connection).Table<StreamedRow>().BulkInsert(Stopping(), cancellation.Token)));
                await Record.ExceptionAsync(() => fixture.Database.Use(connection).Table<StreamedRow>().BulkInsert([new StreamedRow { Id = "after" }], Cancel));

                transaction.Rollback();
            }

            Assert.Equal(0, await Stored());
        }

        //Enlisted by hand: no transaction is current, and only the connection knows it is in one.
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task A_bulk_insert_on_a_connection_enlisted_in_a_transaction_is_part_of_it(bool commit)
        {
            using var transaction = new CommittableTransaction();
            await using var connection = await OpenAsync();
            var session = fixture.Database.Use(connection);
            connection.EnlistTransaction(transaction);

            await session.Table<StreamedRow>().BulkInsert(Rows(), Cancel);
            if (commit)
                transaction.Commit();
            else
                transaction.Rollback();

            Assert.Equal(commit ? 3 : 0, await Stored());
        }
    }
}
