using System.Data;
using cl2j.Database.IntegrationTests;
using Npgsql;
using Xunit;

namespace cl2j.Database.PostgreSql.IntegrationTests
{
    /// <summary>PostgreSQL's run of the shared <see cref="BulkInsertStreamingTestsBase"/>.</summary>
    [Collection(PostgreSqlGroup.Name)]
    public class BulkInsertStreamingTests(PostgreSqlFixture fixture) : BulkInsertStreamingTestsBase(fixture)
    {
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task A_source_cannot_query_the_connection_it_is_being_written_to(bool inACallersTransaction)
        {
            var (failure, state, _) = await BulkInsertFromASourceQueryingItsConnection(inACallersTransaction);

            Assert.IsType<NpgsqlOperationInProgressException>(failure);
            Assert.Equal(ConnectionState.Open, state);
        }
    }
}
