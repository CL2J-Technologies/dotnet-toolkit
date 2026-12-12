using System.Transactions;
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
            return (await connection.Query<StreamedRow>((object?)null, Cancel)).Count;
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task A_bulk_insert_on_a_connection_opened_in_a_transaction_scope_is_part_of_it(bool complete)
        {
            using (var scope = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
            {
                await using var connection = await OpenAsync();
                await connection.BulkInsert(Rows(), Cancel);

                if (complete)
                    scope.Complete();
            }

            Assert.Equal(complete ? 3 : 0, await Stored());
        }

        //Enlisted by hand: no transaction is current, and only the connection knows it is in one.
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task A_bulk_insert_on_a_connection_enlisted_in_a_transaction_is_part_of_it(bool commit)
        {
            using var transaction = new CommittableTransaction();
            await using var connection = await OpenAsync();
            connection.EnlistTransaction(transaction);

            await connection.BulkInsert(Rows(), Cancel);
            if (commit)
                transaction.Commit();
            else
                transaction.Rollback();

            Assert.Equal(commit ? 3 : 0, await Stored());
        }
    }
}
