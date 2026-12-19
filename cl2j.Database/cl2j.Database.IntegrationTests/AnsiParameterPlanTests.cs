using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     What <see cref="AnsiString"/> is for, proved on SQL Server: raw SQL compared with a
    ///     <c>varchar</c> column seeks the index when the parameter is an <see cref="AnsiString"/>,
    ///     and scans it, converting the column, when the parameter is a plain string. The model is
    ///     <see cref="ParameterTypingPlanTests"/>, which proves the same for the keys of an entity.
    ///
    ///     <para>
    ///     The plain string is the negative control: the same table, text and value, only the
    ///     parameter type differs. If it did not scan, the seek of the others would prove nothing.
    ///     </para>
    /// </summary>
    [Collection(SqlServerCollection.Name)]
    public class AnsiParameterPlanTests(SqlServerFixture fixture) : IAsyncLifetime
    {
        private const string Statement = "SELECT [Code],[Label] FROM [AnsiKeyed] WHERE [Code]=@Code";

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
        public async Task An_AnsiString_parameter_seeks_the_index()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await ClearPlanCacheAsync(connection);

            var rows = await session.Query<AnsiKeyedRow>(Statement, new { Code = new AnsiString("code-007") }, TestContext.Current.CancellationToken);

            Assert.Equal("label 7", Assert.Single(rows).Label);
            var plan = await FindPlanAsync(connection);
            Assert.NotNull(plan);
            Report("AnsiString", plan);
            Assert.Contains("Index Seek", Operators(plan), StringComparison.Ordinal);
            Assert.DoesNotContain("Scan", Operators(plan), StringComparison.Ordinal);
            Assert.DoesNotContain("CONVERT_IMPLICIT", plan, StringComparison.Ordinal);
        }

        [Fact]
        public async Task A_plain_string_parameter_converts_the_column_and_scans()
        {
            //The negative control.
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await ClearPlanCacheAsync(connection);

            var rows = await session.Query<AnsiKeyedRow>(Statement, new { Code = "code-007" }, TestContext.Current.CancellationToken);

            Assert.Equal("label 7", Assert.Single(rows).Label);
            var plan = await FindPlanAsync(connection);
            Assert.NotNull(plan);
            Report("plain string", plan);
            Assert.Contains("Index Scan", Operators(plan), StringComparison.Ordinal);
            Assert.DoesNotContain("Seek", Operators(plan), StringComparison.Ordinal);
            Assert.Contains("CONVERT_IMPLICIT", plan, StringComparison.Ordinal);
        }

        [Fact]
        public async Task An_AnsiString_hole_of_Sql_seeks_the_index_and_a_plain_string_hole_scans()
        {
            //Through dependency injection, which gives the database its command builder: Sql needs one.
            var services = new ServiceCollection();
            fixture.AddDatabase(services, null, o => o.ConnectionString = fixture.ConnectionString);
            await using var provider = services.BuildServiceProvider();
            var database = provider.GetRequiredService<Databases.IDatabase>();
            await using var connection = await fixture.OpenAsync();
            var ansi = new AnsiString("code-007");
            var plain = "code-007";

            await ClearPlanCacheAsync(connection);
            var seeked = await database.Sql($"SELECT [Code],[Label] FROM [AnsiKeyed] WHERE [Code]={ansi}").Query<AnsiKeyedRow>(TestContext.Current.CancellationToken);
            var seekPlan = await FindPlanAsync(connection);

            await ClearPlanCacheAsync(connection);
            var scanned = await database.Sql($"SELECT [Code],[Label] FROM [AnsiKeyed] WHERE [Code]={plain}").Query<AnsiKeyedRow>(TestContext.Current.CancellationToken);
            var scanPlan = await FindPlanAsync(connection);

            Assert.Equal("label 7", Assert.Single(seeked).Label);
            Assert.Equal("label 7", Assert.Single(scanned).Label);
            Assert.NotNull(seekPlan);
            Assert.NotNull(scanPlan);
            Report("Sql(...) AnsiString hole", seekPlan);
            Report("Sql(...) plain string hole", scanPlan);
            Assert.Contains("Index Seek", Operators(seekPlan), StringComparison.Ordinal);
            Assert.DoesNotContain("CONVERT_IMPLICIT", seekPlan, StringComparison.Ordinal);
            Assert.Contains("Index Scan", Operators(scanPlan), StringComparison.Ordinal);
            Assert.Contains("CONVERT_IMPLICIT", scanPlan, StringComparison.Ordinal);
        }

        [Fact]
        public async Task An_AnsiString_with_a_Length_still_seeks_the_index()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await ClearPlanCacheAsync(connection);

            await session.Query<AnsiKeyedRow>(Statement, new { Code = new AnsiString("code-007", 50) }, TestContext.Current.CancellationToken);

            var plan = await FindPlanAsync(connection);
            Assert.NotNull(plan);
            Assert.Contains("Index Seek", Operators(plan), StringComparison.Ordinal);
            Assert.DoesNotContain("CONVERT_IMPLICIT", plan, StringComparison.Ordinal);
        }

        //The physical operators of the plan, in the order the plan lists them, and the numbers the
        //report quotes: what the optimizer estimates for the statement.
        private static string Operators(string plan)
            => string.Join(", ", Regex.Matches(plan, "PhysicalOp=\"([^\"]+)\"").Select(m => m.Groups[1].Value));

        private static void Report(string kind, string plan)
        {
            var cost = Regex.Match(plan, "StatementSubTreeCost=\"([^\"]+)\"").Groups[1].Value;
            var rows = Regex.Match(plan, "EstimateRows=\"([^\"]+)\"").Groups[1].Value;
            var estimated = double.Parse(cost, CultureInfo.InvariantCulture);
            TestContext.Current.TestOutputHelper?.WriteLine($"ANSI PLAN [{kind}]: operators = {Operators(plan)}; estimated cost = {estimated.ToString("G6", CultureInfo.InvariantCulture)}; estimated rows = {rows}");
        }

        private static async Task ClearPlanCacheAsync(System.Data.Common.DbConnection connection)
        {
            //A container of our own, so emptying the cache costs nothing and keeps the lookup below
            //from finding a plan left by another test.
            await using var command = connection.CreateCommand();
            command.CommandText = "DBCC FREEPROCCACHE WITH NO_INFOMSGS";
            await command.ExecuteNonQueryAsync();
        }

        private static async Task<string?> FindPlanAsync(System.Data.Common.DbConnection connection)
        {
            //No brackets in the pattern: in T-SQL LIKE, [...] is a character class. The statements
            //all name the table as AnsiKeyed. query_plan IS NOT NULL because the plan of some cached
            //entries is not returned, and a null plan would read as "no conversion found".
            await using var command = connection.CreateCommand();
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

            return await command.ExecuteScalarAsync() as string;
        }
    }
}
