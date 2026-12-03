using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>SQL Server's run of the shared <see cref="TypeMapperTestsBase"/>, without the generated readers.</summary>
    [Collection(SqlServerCollection.Name)]
    public class TypeMapperRuntimeReaderTests(SqlServerFixture fixture) : TypeMapperTestsBase(fixture)
    {
        protected override bool DisableGeneratedReaders => true;
    }
}
