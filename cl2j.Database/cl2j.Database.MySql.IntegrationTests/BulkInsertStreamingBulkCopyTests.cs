using System.Data;
using cl2j.Database.IntegrationTests;
using Xunit;

namespace cl2j.Database.MySql.IntegrationTests
{
    /// <summary>MySQL's run of the shared <see cref="BulkInsertStreamingTestsBase"/>, with MySqlBulkCopy.</summary>
    [Collection(MySqlTestGroup.Name)]
    public class BulkInsertStreamingBulkCopyTests(MySqlFixture fixture) : BulkInsertStreamingTestsBase(fixture.BulkCopy)
    {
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
