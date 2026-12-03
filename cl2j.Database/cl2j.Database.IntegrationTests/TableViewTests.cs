using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>SQL Server's run of the shared <see cref="TableViewTestsBase"/>.</summary>
    [Collection(SqlServerCollection.Name)]
    public class TableViewTests(SqlServerFixture fixture) : TableViewTestsBase(fixture)
    {
    }
}
