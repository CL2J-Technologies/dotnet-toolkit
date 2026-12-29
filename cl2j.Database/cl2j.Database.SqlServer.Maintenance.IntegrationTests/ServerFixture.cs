using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Microsoft.Data.SqlClient;
using Testcontainers.MsSql;
using Xunit;

namespace cl2j.Database.SqlServer.Maintenance.IntegrationTests
{
    /// <summary>
    ///     One SQL Server container for the whole assembly, and a database of its own for each test.
    ///     The tests fail rather than skip without Docker.
    /// </summary>
    public class ServerFixture : IAsyncLifetime
    {
        private MsSqlContainer container = null!;
        private int databases;

        protected virtual string Edition => "Developer";

        public async ValueTask InitializeAsync()
        {
            container = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").WithEnvironment("MSSQL_PID", Edition).Build();
            await container.StartAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await container.DisposeAsync();
            GC.SuppressFinalize(this);
        }

        public async Task<TestDatabase> CreateDatabase()
        {
            var name = "db" + Interlocked.Increment(ref databases).ToString(CultureInfo.InvariantCulture);
            //No automatic statistic: a test says which there are, and when they are refreshed.
            await new TestDatabase(container.GetConnectionString(), name).Execute($"CREATE DATABASE {name}",
                $"ALTER DATABASE {name} SET AUTO_UPDATE_STATISTICS OFF, AUTO_CREATE_STATISTICS OFF");

            var builder = new SqlConnectionStringBuilder(container.GetConnectionString()) { InitialCatalog = name };
            return new TestDatabase(builder.ConnectionString, name);
        }
    }

    //An edition without online rebuild.
    public sealed class ExpressFixture : ServerFixture
    {
        protected override string Edition => "Express";
    }

    [SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "xUnit collection definition, not a collection type.")]
    [CollectionDefinition(Name)]
    public sealed class ServerCollection : ICollectionFixture<ServerFixture>
    {
        public const string Name = "sql-server";
    }

    /// <summary>
    ///     Sets up and reads a database with SqlClient alone, so that no assertion goes through the
    ///     code it checks.
    /// </summary>
    public sealed class TestDatabase(string connectionString, string name)
    {
        public const string Password = "Test-Passw0rd!";
        private int logins;

        public string ConnectionString { get; } = connectionString;

        public string Name { get; } = name;

        public async Task<SqlConnection> Open()
        {
            var connection = new SqlConnection(ConnectionString);
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            return connection;
        }

        //One batch each.
        public async Task Execute(params string[] batches)
        {
            await using var connection = await Open();
            foreach (var batch in batches)
            {
                await using var command = new SqlCommand(batch, connection) { CommandTimeout = 120 };
                await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            }
        }

        public async Task<T> Scalar<T>(string sql)
        {
            await using var connection = await Open();
            await using var command = new SqlCommand(sql, connection);
            var value = await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
            return (T)Convert.ChangeType(value, typeof(T), CultureInfo.InvariantCulture)!;
        }

        /// <summary>
        ///     A table with a clustered primary key and pages filled to about 40 percent: rows are
        ///     inserted wide, then shortened in place, which leaves no ghost record behind.
        /// </summary>
        public async Task HalfEmptyTable(string table, string key = "pk", int rows = 2000, string options = "")
        {
            await Execute(
                $"CREATE TABLE {table} (id int IDENTITY NOT NULL, filler varchar(400) NOT NULL, CONSTRAINT {key} PRIMARY KEY CLUSTERED (id) {options})",
                $"INSERT {table} (filler) SELECT TOP ({rows}) REPLICATE('a', 400) FROM sys.all_columns a CROSS JOIN sys.all_columns b",
                $"UPDATE {table} SET filler = REPLICATE('a', 150)");
        }

        public async Task<double> Fullness(string table, int indexId = 1) => await Scalar<double>(
            $"SELECT SUM(avg_page_space_used_in_percent * page_count) / SUM(page_count) FROM sys.dm_db_index_physical_stats(DB_ID(), OBJECT_ID('{table.Replace("'", "''", StringComparison.Ordinal)}'), {indexId}, NULL, 'SAMPLED') WHERE index_level = 0 AND alloc_unit_type_desc = 'IN_ROW_DATA'");

        /// <summary>A login of its own, with a user in this database, given what <paramref name="grants"/> names <c>{0}</c>.</summary>
        public async Task<string> Login(params string[] grants)
        {
            var login = $"{Name}_u{Interlocked.Increment(ref logins)}";
            await Execute($"CREATE LOGIN {login} WITH PASSWORD = '{Password}'", $"CREATE USER {login} FOR LOGIN {login}");
            await Execute([.. grants.Select(g => string.Format(CultureInfo.InvariantCulture, g, login))]);

            return new SqlConnectionStringBuilder(ConnectionString) { UserID = login, Password = Password }.ConnectionString;
        }
    }
}
