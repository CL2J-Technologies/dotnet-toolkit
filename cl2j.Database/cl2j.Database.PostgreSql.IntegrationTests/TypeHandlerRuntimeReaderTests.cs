using cl2j.Database.IntegrationTests;
using Xunit;

namespace cl2j.Database.PostgreSql.IntegrationTests
{
    /// <summary>PostgreSQL's run of the shared <see cref="TypeHandlerTestsBase"/>, without the generated readers.</summary>
    [Collection(PostgreSqlGroup.Name)]
    public class TypeHandlerRuntimeReaderTests(PostgreSqlFixture fixture) : TypeHandlerTestsBase(fixture)
    {
        protected override bool DisableGeneratedReaders => true;
    }
}
