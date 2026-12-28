using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>SQL Server's run of the shared <see cref="AmbientTransactionTestsBase"/>. Nothing differs, so nothing is overridden.</summary>
    [Collection(SqlServerCollection.Name)]
    public class AmbientTransactionTests(SqlServerFixture fixture) : AmbientTransactionTestsBase(fixture)
    {
    }
}
