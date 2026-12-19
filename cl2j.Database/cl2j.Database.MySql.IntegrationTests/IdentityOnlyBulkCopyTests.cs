using cl2j.Database.IntegrationTests;
using Xunit;

namespace cl2j.Database.MySql.IntegrationTests
{
    /// <summary>MySQL's run of the shared <see cref="cl2j.Database.IntegrationTests.IdentityOnlyTestsBase"/>, with MySqlBulkCopy.</summary>
    [Collection(MySqlTestGroup.Name)]
    public class IdentityOnlyBulkCopyTests(MySqlFixture fixture) : IdentityOnlyTestsBase(fixture.BulkCopy)
    {
    }
}
