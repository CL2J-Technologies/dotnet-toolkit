using cl2j.Database.IntegrationTests;
using Xunit;

namespace cl2j.Database.MySql.IntegrationTests
{
    /// <summary>MySQL's run of the shared <see cref="DateColumnReadTestsBase"/>.</summary>
    [Collection(MySqlTestGroup.Name)]
    public class DateColumnReadTests(MySqlFixture fixture) : DateColumnReadTestsBase(fixture)
    {
    }
}
