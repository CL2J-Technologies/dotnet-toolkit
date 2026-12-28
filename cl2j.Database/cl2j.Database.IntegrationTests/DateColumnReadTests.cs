using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>SQL Server's run of the shared <see cref="DateColumnReadTestsBase"/>.</summary>
    [Collection(SqlServerCollection.Name)]
    public class DateColumnReadTests(SqlServerFixture fixture) : DateColumnReadTestsBase(fixture)
    {
    }
}
