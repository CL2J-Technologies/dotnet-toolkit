using cl2j.Database.IntegrationTests;
using Xunit;

namespace cl2j.Database.MySql.IntegrationTests
{
    /// <summary>MySQL's run of the shared <see cref="StreamingTestsBase"/>. Nothing differs, so nothing is overridden.</summary>
    [Collection(MySqlTestGroup.Name)]
    public class StreamingTests(MySqlFixture fixture) : StreamingTestsBase(fixture)
    {
    }
}
