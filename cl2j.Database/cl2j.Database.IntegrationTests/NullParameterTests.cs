using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>SQL Server's run of the shared <see cref="NullParameterTestsBase"/>. Nothing differs, so nothing is overridden.</summary>
    [Collection(SqlServerCollection.Name)]
    public class NullParameterTests(SqlServerFixture fixture) : NullParameterTestsBase(fixture)
    {
    }
}
