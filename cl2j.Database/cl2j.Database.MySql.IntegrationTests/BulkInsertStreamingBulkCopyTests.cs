using System.Data;
using cl2j.Database.IntegrationTests;
using Xunit;

namespace cl2j.Database.MySql.IntegrationTests
{
    /// <summary>MySQL's run of the shared <see cref="BulkInsertStreamingTestsBase"/>, with MySqlBulkCopy.</summary>
    [Collection(MySqlTestGroup.Name)]
    public class BulkInsertStreamingBulkCopyTests(MySqlFixture fixture) : BulkInsertStreamingTestsBase(fixture.BulkCopy)
    {
        //The load is stopped by the server, and the rows it had been given with it.
        [Fact]
        public async Task A_cancelled_load_leaves_no_row_in_the_transaction_of_the_caller()
        {
            await using var connection = await OpenAsync();
            await using var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            IEnumerable<StreamedRow> Source()
            {
                for (var i = 0; i < RowsBeforeTheFailure; ++i)
                    yield return new StreamedRow { Id = $"{i}" };

                cancellation.Cancel();
                while (true)
                    yield return new StreamedRow { Id = $"more {Guid.NewGuid()}" };
            }

            await Assert.ThrowsAsync<OperationCanceledException>(() => fixture.Database.Use(connection, transaction).Table<StreamedRow>().BulkInsert(Source().Take(100_000), cancellation.Token));

            Assert.Empty(await fixture.Database.Use(connection, transaction).Table<StreamedRow>().Query((object?)null, TestContext.Current.CancellationToken));
            await transaction.RollbackAsync(TestContext.Current.CancellationToken);
        }

        //Without a transaction of the caller, the provider has begun one, which the source's command
        //does not have: refused for that, before the connection is found busy.
        [Theory]
        [InlineData(false, "active transaction")]
        [InlineData(true, "already in use")]
        public async Task A_source_cannot_query_the_connection_it_is_being_written_to(bool inACallersTransaction, string refusal)
        {
            var (failure, state, _) = await BulkInsertFromASourceQueryingItsConnection(inACallersTransaction);

            Assert.IsType<InvalidOperationException>(failure);
            Assert.Contains(refusal, failure.Message, StringComparison.Ordinal);
            Assert.Equal(ConnectionState.Open, state);
        }
    }
}
