using Xunit;

namespace cl2j.Database.PostgreSql.IntegrationTests
{
    /// <summary>PostgreSQL's run of the shared <see cref="cl2j.Database.IntegrationTests.KeyCharacterTestsBase"/>.</summary>
    [Collection(PostgreSqlGroup.Name)]
    public class KeyCharacterTests(PostgreSqlFixture fixture) : cl2j.Database.IntegrationTests.KeyCharacterTestsBase(fixture)
    {
    }
}
