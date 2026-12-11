using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>SQL Server's run of the shared <see cref="InterpolatedSqlTestsBase"/>. Nothing differs, so nothing is overridden.</summary>
    [Collection(SqlServerCollection.Name)]
    public class InterpolatedSqlTests(SqlServerFixture fixture) : InterpolatedSqlTestsBase(fixture)
    {
    }
}
