using cl2j.Database.IntegrationTests;
using Xunit;

namespace cl2j.Database.PostgreSql.IntegrationTests
{
    /// <summary>PostgreSQL's run of the shared <see cref="TypeMapperTestsBase"/>.</summary>
    [Collection(PostgreSqlGroup.Name)]
    public class TypeMapperTests(PostgreSqlFixture fixture) : TypeMapperTestsBase(fixture)
    {
    }
}
