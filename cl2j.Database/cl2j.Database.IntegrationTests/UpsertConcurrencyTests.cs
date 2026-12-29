using System.Data.Common;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>SQL Server's run of the shared <see cref="UpsertConcurrencyTestsBase"/>.</summary>
    [Collection(SqlServerCollection.Name)]
    public class UpsertConcurrencyTests(SqlServerFixture fixture) : UpsertConcurrencyTestsBase(fixture)
    {
        protected override async Task AssertNoTransaction(DbConnection connection)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT @@TRANCOUNT";

            Assert.Equal(0, await command.ExecuteScalarAsync(Cancel));
        }
    }
}
