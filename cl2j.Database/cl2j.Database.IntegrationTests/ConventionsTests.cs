using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>SQL Server's run of the shared <see cref="cl2j.Database.IntegrationTests.ConventionsTestsBase"/>. Nothing differs, so nothing is overridden.</summary>
    [Collection(SqlServerCollection.Name)]
    public class ConventionsTests(SqlServerFixture fixture) : cl2j.Database.IntegrationTests.ConventionsTestsBase(fixture)
    {
    }
}
