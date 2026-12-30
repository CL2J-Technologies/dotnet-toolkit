using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>SQL Server's run of the shared <see cref="KeyCharacterTestsBase"/>.</summary>
    [Collection(SqlServerCollection.Name)]
    public class KeyCharacterTests(SqlServerFixture fixture) : KeyCharacterTestsBase(fixture)
    {
    }
}
