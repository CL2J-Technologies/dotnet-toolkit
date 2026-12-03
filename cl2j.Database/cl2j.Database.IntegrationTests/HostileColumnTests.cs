using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>The shared <see cref="HostileColumnTestsBase"/> on this server.</summary>
    [Collection(SqlServerCollection.Name)]
    public class HostileColumnTests(SqlServerFixture fixture) : HostileColumnTestsBase(fixture)
    {
    }
}
