using Xunit;

namespace cl2j.Database.PostgreSql.IntegrationTests
{
    /// <summary>PostgreSQL's run of the shared <see cref="cl2j.Database.IntegrationTests.SurfaceGapTestsBase"/>. Nothing differs, so nothing is overridden.</summary>
    [Collection(PostgreSqlGroup.Name)]
    public class SurfaceGapTests(PostgreSqlFixture fixture) : cl2j.Database.IntegrationTests.SurfaceGapTestsBase(fixture)
    {
    }
}
