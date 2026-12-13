using Xunit;

namespace cl2j.Database.MySql.IntegrationTests
{
    /// <summary>The shared <see cref="cl2j.Database.IntegrationTests.ConventionsTestsBase"/> with bulk inserts through MySqlBulkCopy.</summary>
    [Collection(MySqlTestGroup.Name)]
    public class ConventionsBulkCopyTests(MySqlFixture fixture) : cl2j.Database.IntegrationTests.ConventionsTestsBase(fixture.BulkCopy)
    {
    }
}
