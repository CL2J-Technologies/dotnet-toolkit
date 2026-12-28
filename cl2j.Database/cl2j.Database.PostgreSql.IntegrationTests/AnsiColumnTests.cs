using Xunit;

namespace cl2j.Database.PostgreSql.IntegrationTests
{
    /// <summary>PostgreSQL's run of the shared <see cref="cl2j.Database.IntegrationTests.AnsiColumnTestsBase"/>. Nothing differs, so nothing is overridden.</summary>
    [Collection(PostgreSqlGroup.Name)]
    public class AnsiColumnTests(PostgreSqlFixture fixture) : cl2j.Database.IntegrationTests.AnsiColumnTestsBase(fixture)
    {
    }
}
