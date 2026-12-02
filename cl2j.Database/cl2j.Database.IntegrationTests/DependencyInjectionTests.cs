using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>SQL Server's run of the shared <see cref="DependencyInjectionTestsBase"/>. Nothing differs, so nothing is overridden.</summary>
    [Collection(SqlServerCollection.Name)]
    public class DependencyInjectionTests(SqlServerFixture fixture) : DependencyInjectionTestsBase(fixture)
    {
    }
}
