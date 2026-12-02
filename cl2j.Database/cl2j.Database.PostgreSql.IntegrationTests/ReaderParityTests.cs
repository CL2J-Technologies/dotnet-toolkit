using Xunit;

namespace cl2j.Database.PostgreSql.IntegrationTests
{
    /// <summary>PostgreSQL's run of the shared <see cref="cl2j.Database.IntegrationTests.ReaderParityTestsBase"/>.</summary>
    [Collection(PostgreSqlGroup.Name)]
    public class ReaderParityTests(PostgreSqlFixture fixture) : cl2j.Database.IntegrationTests.ReaderParityTestsBase(fixture)
    {
    }
}
