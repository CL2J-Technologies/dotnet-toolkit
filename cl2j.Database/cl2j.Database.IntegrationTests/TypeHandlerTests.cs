using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>SQL Server's run of the shared <see cref="TypeHandlerTestsBase"/>.</summary>
    [Collection(SqlServerCollection.Name)]
    public class TypeHandlerTests(SqlServerFixture fixture) : TypeHandlerTestsBase(fixture)
    {
    }
}
