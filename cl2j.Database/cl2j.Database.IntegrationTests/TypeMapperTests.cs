using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>SQL Server's run of the shared <see cref="TypeMapperTestsBase"/>.</summary>
    [Collection(SqlServerCollection.Name)]
    public class TypeMapperTests(SqlServerFixture fixture) : TypeMapperTestsBase(fixture)
    {
    }
}
