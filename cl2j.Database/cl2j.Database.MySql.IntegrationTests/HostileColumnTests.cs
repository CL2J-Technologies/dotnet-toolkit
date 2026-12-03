using cl2j.Database.IntegrationTests;
using Xunit;

namespace cl2j.Database.MySql.IntegrationTests
{
    /// <summary>The shared <see cref="HostileColumnTestsBase"/> on this server.</summary>
    [Collection(MySqlTestGroup.Name)]
    public class HostileColumnTests(MySqlFixture fixture) : HostileColumnTestsBase(fixture)
    {
    }

    /// <summary>The same, bulk insert by MySqlBulkCopy.</summary>
    [Collection(MySqlTestGroup.Name)]
    public class HostileColumnBulkCopyTests(MySqlFixture fixture) : HostileColumnTestsBase(fixture.BulkCopy)
    {
    }
}
