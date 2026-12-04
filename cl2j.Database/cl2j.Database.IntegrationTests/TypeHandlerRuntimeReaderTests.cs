using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>SQL Server's run of the shared <see cref="TypeHandlerTestsBase"/>, without the generated readers.</summary>
    [Collection(SqlServerCollection.Name)]
    public class TypeHandlerRuntimeReaderTests(SqlServerFixture fixture) : TypeHandlerTestsBase(fixture)
    {
        protected override bool DisableGeneratedReaders => true;
    }
}
