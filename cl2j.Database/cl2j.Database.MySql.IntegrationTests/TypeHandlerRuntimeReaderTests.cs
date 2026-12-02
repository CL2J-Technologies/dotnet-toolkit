using cl2j.Database.IntegrationTests;
using Xunit;

namespace cl2j.Database.MySql.IntegrationTests
{
    /// <summary>MySQL's run of the shared <see cref="TypeHandlerTestsBase"/>, without the generated readers.</summary>
    [Collection(MySqlTestGroup.Name)]
    public class TypeHandlerRuntimeReaderTests(MySqlFixture fixture) : TypeHandlerTestsBase(fixture)
    {
        protected override bool DisableGeneratedReaders => true;
    }
}
