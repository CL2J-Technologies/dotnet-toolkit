using cl2j.Database.IntegrationTests;
using Xunit;

namespace cl2j.Database.PostgreSql.IntegrationTests
{
    /// <summary>PostgreSQL's run of the shared <see cref="TableViewTestsBase"/>.</summary>
    [Collection(PostgreSqlGroup.Name)]
    public class TableViewTests(PostgreSqlFixture fixture) : TableViewTestsBase(fixture)
    {
        private readonly PostgreSqlFixture server = fixture;

        //PostgreSQL keeps 63 bytes of an identifier and drops the rest without a word.
        protected override int MaxTableName => 63;

        protected override int MaxConstraintName => 63;

        protected override async Task CreateOtherSchema()
        {
            await using var connection = await server.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"CREATE SCHEMA IF NOT EXISTS {OtherSchema}";
            await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }
    }

    /// <summary>The same, without the generated readers.</summary>
    [Collection(PostgreSqlGroup.Name)]
    public class TableViewRuntimeReaderTests(PostgreSqlFixture fixture) : TableViewTests(fixture)
    {
        protected override bool DisableGeneratedReaders => true;
    }
}
