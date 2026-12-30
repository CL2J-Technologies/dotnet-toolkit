using System.Data.Common;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     Lists of keys of varying length share a few plans, and the rows are those of the keys
    ///     asked for, however many times one is repeated to reach the length.
    /// </summary>
    [Collection(SqlServerCollection.Name)]
    public class QueryKeysPlanTests(SqlServerFixture fixture)
    {
        [Fact]
        public async Task Lists_of_close_lengths_share_their_plans()
        {
            var cancel = TestContext.Current.CancellationToken;
            var name = "KeyPlans_" + Guid.NewGuid().ToString("N");
            await using var connection = await fixture.OpenAsync();
            var table = fixture.Database.Use(connection).Table<TransactedRow>(name);
            await table.CreateTable(cancel);
            try
            {
                var ids = Enumerable.Range(10, 32).Select(i => $"row-{i}").ToList();
                await table.BulkInsert(ids.Select(id => new TransactedRow { Id = id }), cancel);

                for (var count = 17; count <= 32; count++)
                {
                    var rows = await table.QueryKeys(ids.Take(count), cancel);

                    Assert.Equal(ids.Take(count), rows.Select(row => row.Id).Order(StringComparer.Ordinal));
                }

                //Sixteen lengths asked for, eight sent: 18, 20 and so on up to 32.
                Assert.Equal(8, await CachedPlans(connection, name));
            }
            finally
            {
                await table.DropTableIfExists(cancel);
            }
        }

        private static async Task<int> CachedPlans(DbConnection connection, string table)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT COUNT(*)
                FROM sys.dm_exec_cached_plans p
                CROSS APPLY sys.dm_exec_sql_text(p.plan_handle) t
                WHERE t.text LIKE @filter AND t.text NOT LIKE '%dm_exec%';
                """;
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@filter";
            parameter.Value = $"%{table}%IN (%";
            command.Parameters.Add(parameter);
            return (int)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
        }
    }
}
