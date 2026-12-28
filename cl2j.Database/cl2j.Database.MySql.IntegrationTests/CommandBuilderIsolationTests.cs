using cl2j.Database.IntegrationTests;
using Xunit;

namespace cl2j.Database.MySql.IntegrationTests
{
    /// <summary>
    ///     MySQL's run of the shared <see cref="cl2j.Database.IntegrationTests.CommandBuilderIsolationTestsBase"/>. Nothing differs, so
    ///     nothing is overridden.
    /// </summary>
    [Collection(MySqlTestGroup.Name)]
    public class CommandBuilderIsolationTests(MySqlFixture fixture) : CommandBuilderIsolationTestsBase(fixture)
    {
    }
}
