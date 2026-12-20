using Microsoft.Data.SqlClient;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     What the filter of a table view declares, proved on SQL Server as <see cref="AnsiParameterPlanTests"/>
    ///     proves it for raw SQL: a <c>varchar</c> key given to <c>Query</c>, <c>QuerySingle</c>,
    ///     <c>QueryStream</c> or <c>Exists</c> seeks the index and converts nothing. The filter was bound from
    ///     the anonymous object, as <c>nvarchar</c>, which converts the column and scans.
    /// </summary>
    [Collection(SqlServerCollection.Name)]
    public class TableViewFilterPlanTests(SqlServerFixture fixture) : IAsyncLifetime
    {
        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        public async ValueTask InitializeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<AnsiKeyedRow>().DropTableIfExists(CancellationToken.None);
            await session.Table<AnsiKeyedRow>().CreateTable();

            for (var i = 0; i < 20; i++)
                await session.Table<AnsiKeyedRow>().Insert(new AnsiKeyedRow { Code = $"code-{i:D3}", Label = $"label {i}" });
        }

        public async ValueTask DisposeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<AnsiKeyedRow>().DropTableIfExists(CancellationToken.None);
            GC.SuppressFinalize(this);
        }

        [Fact]
        public async Task Query_seeks_the_index_of_a_varchar_key()
        {
            var plan = await PlanOf(async session => Assert.Equal("label 7", Assert.Single(await session.Table<AnsiKeyedRow>().Query(new { Code = "code-007" }, Cancel)).Label));

            AssertSeek(plan);
        }

        [Fact]
        public async Task QuerySingle_seeks_the_index_of_a_varchar_key()
        {
            var plan = await PlanOf(async session => Assert.Equal("label 7", (await session.Table<AnsiKeyedRow>().QuerySingle(new { Code = "code-007" }, Cancel))!.Label));

            AssertSeek(plan);
        }

        [Fact]
        public async Task QueryStream_seeks_the_index_of_a_varchar_key()
        {
            var plan = await PlanOf(async session =>
            {
                await foreach (var row in session.Table<AnsiKeyedRow>().QueryStream(new { Code = "code-007" }, Cancel))
                    Assert.Equal("label 7", row.Label);
            });

            AssertSeek(plan);
        }

        [Fact]
        public async Task Exists_seeks_the_index_of_a_varchar_key()
        {
            var plan = await PlanOf(async session => Assert.True(await session.Table<AnsiKeyedRow>().Exists(new { Code = "code-007" }, Cancel)));

            AssertSeek(plan);
        }

        private static void AssertSeek(string? plan)
        {
            Assert.NotNull(plan);
            Assert.Contains("Index Seek", string.Join(", ", System.Text.RegularExpressions.Regex.Matches(plan, "PhysicalOp=\"([^\"]+)\"").Select(m => m.Groups[1].Value)), StringComparison.Ordinal);
            Assert.DoesNotContain("CONVERT_IMPLICIT", plan, StringComparison.Ordinal);
        }

        //The plan of the one statement the operation ran, from a cache emptied just before.
        private async Task<string?> PlanOf(Func<Databases.IDatabaseSession, Task> operation)
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            await using (var clear = connection.CreateCommand())
            {
                clear.CommandText = "DBCC FREEPROCCACHE WITH NO_INFOMSGS";
                await clear.ExecuteNonQueryAsync(Cancel);
            }

            await operation(session);

            await using var command = connection.CreateCommand();
            //No brackets in the pattern: in T-SQL LIKE, [...] is a character class.
            command.CommandText = """
                SELECT TOP 1 CAST(qp.query_plan AS nvarchar(max))
                FROM sys.dm_exec_cached_plans cp
                CROSS APPLY sys.dm_exec_query_plan(cp.plan_handle) qp
                CROSS APPLY sys.dm_exec_sql_text(cp.plan_handle) st
                WHERE st.text LIKE @Pattern
                  AND st.text NOT LIKE '%dm_exec_cached_plans%'
                  AND qp.query_plan IS NOT NULL
                """;
            var parameter = (SqlParameter)command.CreateParameter();
            parameter.ParameterName = "@Pattern";
            parameter.Value = "%AnsiKeyed%";
            command.Parameters.Add(parameter);

            return await command.ExecuteScalarAsync(Cancel) as string;
        }
    }
}
