using Xunit;

namespace cl2j.Database.MySql.IntegrationTests
{
    /// <summary>MySQL's run of the shared <see cref="cl2j.Database.IntegrationTests.ConventionsTestsBase"/>. Nothing differs, so nothing is overridden.</summary>
    [Collection(MySqlTestGroup.Name)]
    public class ConventionsTests(MySqlFixture fixture) : cl2j.Database.IntegrationTests.ConventionsTestsBase(fixture)
    {
    }
}
