using cl2j.Database.IntegrationTests;
using Xunit;

namespace cl2j.Database.MySql.IntegrationTests
{
    /// <summary>MySQL's run of the shared <see cref="TypeMapperTestsBase"/>.</summary>
    [Collection(MySqlTestGroup.Name)]
    public class TypeMapperTests(MySqlFixture fixture) : TypeMapperTestsBase(fixture)
    {
    }
}
