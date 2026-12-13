using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Transactions;
using MySqlConnector;
using Xunit;

namespace cl2j.Database.MySql.IntegrationTests
{
    /// <summary>
    ///     What MySqlConnector 3.0 changed that a caller of the provider can see, on the connections
    ///     the provider is used with. docs/providers/mysql.md quotes them.
    /// </summary>
    [Collection(MySqlTestGroup.Name)]
    public class DriverBehaviourTests(MySqlFixture fixture)
    {
        private const string OtherDatabase = "driver_other";

        private static async Task<string> Raw(DbConnection connection, string sql)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            var value = await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
            return value is null or DBNull ? "<null>" : Convert.ToString(value, CultureInfo.InvariantCulture)!;
        }

        [Fact]
        public async Task A_value_that_cannot_be_read_names_its_column()
        {
            await using var connection = await fixture.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT 'abc' AS `Label`";
            await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
            Assert.True(await reader.ReadAsync(TestContext.Current.CancellationToken));

            var ex = Assert.Throws<InvalidCastException>(() => reader.GetInt32(0));

            Assert.Contains("Label", ex.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task A_transaction_says_it_supports_savepoints()
        {
            await using var connection = await fixture.OpenAsync();
            await using var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);

            Assert.True(transaction.SupportsSavepoints);
        }

        [Fact]
        public async Task A_pooled_connection_whose_database_was_changed_returns_to_its_own_and_keeps_its_session()
        {
            //With ConnectionReset=False, 2.x authenticated again, which also reset the session.
            await fixture.EnsureDatabase(OtherDatabase);
            var builder = new MySqlConnectionStringBuilder(fixture.ConnectionString)
            {
                ConnectionReset = false,
                MaximumPoolSize = 1,
                AllowUserVariables = true,
            };
            string session, database;
            await using (var first = await MySqlFixture.OpenAsync(builder.ConnectionString))
            {
                session = await Raw(first, "SELECT CONNECTION_ID()");
                database = await Raw(first, "SELECT DATABASE()");
                await Raw(first, "SET @marker = 'kept'");
                await first.ChangeDatabaseAsync(OtherDatabase, TestContext.Current.CancellationToken);
            }

            await using var second = await MySqlFixture.OpenAsync(builder.ConnectionString);

            Assert.Equal(session, await Raw(second, "SELECT CONNECTION_ID()"));
            Assert.Equal(database, await Raw(second, "SELECT DATABASE()"));
            Assert.Equal("kept", await Raw(second, "SELECT @marker"));
            await MySqlConnection.ClearPoolAsync((MySqlConnection)second, TestContext.Current.CancellationToken);
        }

        [Fact]
        public async Task A_TransactionScope_with_no_isolation_level_is_serializable()
        {
            var root = new MySqlConnectionStringBuilder(fixture.ConnectionString) { UserID = "root", AutoEnlist = false };
            await using (var setup = await fixture.OpenAsync())
                await Raw(setup, "CREATE TABLE IF NOT EXISTS `My_Scope` (`Id` int)");

            string level;
            var options = new TransactionOptions { IsolationLevel = System.Transactions.IsolationLevel.Unspecified };
            using (new TransactionScope(TransactionScopeOption.RequiresNew, options, TransactionScopeAsyncFlowOption.Enabled))
            {
                await using var connection = await fixture.OpenAsync();
                await Raw(connection, "INSERT INTO `My_Scope` VALUES (1)");
                var id = await Raw(connection, "SELECT CONNECTION_ID()");

                //Only a user with PROCESS sees the running transactions.
                await using var observer = await MySqlFixture.OpenAsync(root.ConnectionString);
                level = await Raw(observer, $"SELECT trx_isolation_level FROM information_schema.innodb_trx WHERE trx_mysql_thread_id = {id}");
            }

            await using (var cleanup = await fixture.OpenAsync())
                await Raw(cleanup, "DROP TABLE `My_Scope`");
            Assert.Equal("SERIALIZABLE", level);
        }

        [Fact]
        public async Task Traces_carry_the_stable_database_conventions_only()
        {
            using var source = new ActivitySource("cl2j.tests");
            using var listener = new ActivityListener
            {
                ShouldListenTo = s => s.Name is "MySqlConnector" or "cl2j.tests",
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            };
            var stopped = new List<Activity>();
            listener.ActivityStopped = activity =>
            {
                lock (stopped)
                    stopped.Add(activity);
            };
            ActivitySource.AddActivityListener(listener);

            ActivityTraceId trace;
            using (var root = source.StartActivity("root"))
            {
                trace = root!.TraceId;
                await using var connection = await fixture.OpenAsync();
                await Raw(connection, "SELECT 1");
            }

            List<string> tags;
            lock (stopped)
                tags = stopped.Where(a => a.TraceId == trace && a.Source.Name == "MySqlConnector")
                    .SelectMany(a => a.TagObjects).Select(t => t.Key).Distinct().ToList();

            Assert.Contains("db.system.name", tags);
            Assert.Contains("db.query.text", tags);
            Assert.DoesNotContain("db.system", tags);
            Assert.DoesNotContain("db.statement", tags);
            Assert.DoesNotContain("db.connection_string", tags);
            Assert.DoesNotContain("db.name", tags);
            Assert.DoesNotContain("db.user", tags);
            Assert.DoesNotContain(tags, tag => tag.StartsWith("net.", StringComparison.Ordinal));
        }

        [Fact]
        public async Task The_tables_schema_counts_rows_as_an_unsigned_long()
        {
            await using var connection = await fixture.OpenAsync();

            var tables = await connection.GetSchemaAsync("Tables", TestContext.Current.CancellationToken);

            Assert.Equal(typeof(ulong), tables.Columns["TABLE_ROWS"]!.DataType);
        }
    }
}
