using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>SQL Server's run of the shared <see cref="UpsertTestsBase"/>.</summary>
    [Collection(SqlServerCollection.Name)]
    public class UpsertTests(SqlServerFixture fixture) : UpsertTestsBase(fixture)
    {
    }
}
