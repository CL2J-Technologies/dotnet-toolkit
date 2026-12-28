using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>SQL Server's run of the shared <see cref="AnsiColumnTestsBase"/>.</summary>
    [Collection(SqlServerCollection.Name)]
    public class AnsiColumnTests(SqlServerFixture fixture) : AnsiColumnTestsBase(fixture)
    {
    }
}
