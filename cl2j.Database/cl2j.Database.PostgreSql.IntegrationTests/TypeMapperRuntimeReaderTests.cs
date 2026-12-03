using cl2j.Database.IntegrationTests;
using Xunit;

namespace cl2j.Database.PostgreSql.IntegrationTests
{
    /// <summary>PostgreSQL's run of the shared <see cref="TypeMapperTestsBase"/>, without the generated readers.</summary>
    [Collection(PostgreSqlGroup.Name)]
    public class TypeMapperRuntimeReaderTests(PostgreSqlFixture fixture) : TypeMapperTestsBase(fixture)
    {
        protected override bool DisableGeneratedReaders => true;
    }
}
