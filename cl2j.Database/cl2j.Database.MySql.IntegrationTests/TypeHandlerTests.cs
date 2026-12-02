using cl2j.Database.IntegrationTests;
using Xunit;

namespace cl2j.Database.MySql.IntegrationTests
{
    /// <summary>MySQL's run of the shared <see cref="TypeHandlerTestsBase"/>, with the batched INSERT bulk strategy.</summary>
    [Collection(MySqlTestGroup.Name)]
    public class TypeHandlerTests(MySqlFixture fixture) : TypeHandlerTestsBase(fixture)
    {
    }
}
