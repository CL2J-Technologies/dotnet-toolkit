using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>SQL Server's run of the shared <see cref="ReaderParityTestsBase"/>.</summary>
    [Collection(SqlServerCollection.Name)]
    public class ReaderParityTests(SqlServerFixture fixture) : ReaderParityTestsBase(fixture)
    {
    }
}
