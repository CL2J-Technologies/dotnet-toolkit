using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>SQL Server's run of the shared <see cref="BulkInsertStreamingTestsBase"/>.</summary>
    [Collection(SqlServerCollection.Name)]
    public class BulkInsertStreamingTests(SqlServerFixture fixture) : BulkInsertStreamingTestsBase(fixture)
    {
        //SqlBulkCopy without a transaction keeps the rows it had sent when its token is cancelled.
        protected override int RowsKeptByACancelledBulkInsert => RowsBeforeTheFailure;
    }
}
