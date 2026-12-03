using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>SQL Server's run of the shared <see cref="TableViewTestsBase"/>, without the generated readers.</summary>
    [Collection(SqlServerCollection.Name)]
    public class TableViewRuntimeReaderTests(SqlServerFixture fixture) : TableViewTestsBase(fixture)
    {
        protected override bool DisableGeneratedReaders => true;
    }
}
