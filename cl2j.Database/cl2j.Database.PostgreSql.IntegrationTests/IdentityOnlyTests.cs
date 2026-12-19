using Xunit;

namespace cl2j.Database.PostgreSql.IntegrationTests
{
    /// <summary>PostgreSQL's run of the shared <see cref="cl2j.Database.IntegrationTests.IdentityOnlyTestsBase"/>. Nothing differs, so nothing is overridden.</summary>
    [Collection(PostgreSqlGroup.Name)]
    public class IdentityOnlyTests(PostgreSqlFixture fixture) : cl2j.Database.IntegrationTests.IdentityOnlyTestsBase(fixture)
    {
    }
}
