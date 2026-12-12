using System.Data.Common;
using System.Runtime.CompilerServices;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
using cl2j.Database.IntegrationTests;
using cl2j.Database.Testing.DerivedMySql;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MySqlConnector;
using Testcontainers.MySql;
using Xunit;

namespace cl2j.Database.MySql.IntegrationTests
{
    /// <summary>
    ///     The fixture of <c>cl2j.Database.MySql.IntegrationTests</c>, under the same name so that the
    ///     linked test classes take it, with <see cref="DerivedMySqlCommandBuilder"/> in place of the
    ///     builder of the library: in the containers, and in the static registry that resolves a bare
    ///     connection.
    /// </summary>
    public sealed class MySqlFixture : IAsyncLifetime, IDatabaseFixture
    {
        //8.4 is the current LTS. Pinned rather than floating, for the same reason the SQL Server
        //image is. local_infile is off by default since 8.0: the server has to allow what
        //MySqlBulkCopy asks of it.
        private readonly MySqlContainer container =
            new MySqlBuilder("mysql:8.4")
                .WithCommand("--local-infile=1")
                .Build();

        /// <summary>The plain connection string: bulk insert uses multi-row INSERT statements.</summary>
        public string ConnectionString { get; private set; } = string.Empty;

        /// <summary>With <c>AllowLoadLocalInfile=true</c>: bulk insert uses MySqlBulkCopy.</summary>
        public string BulkCopyConnectionString { get; private set; } = string.Empty;

        /// <summary>This fixture as seen through <see cref="BulkCopyConnectionString"/>.</summary>
        public IDatabaseFixture BulkCopy { get; private set; } = null!;

        public Type ConnectionType => typeof(MySqlConnection);

        public Type ServerExceptionType => typeof(MySqlException);

        //The catalog spans every database on the server.
        public string CatalogScopeFilter => " AND TABLE_SCHEMA = DATABASE()";

        //Typed as the interface on purpose: the facade tests exist to go through IDatabase.
        public IDatabase CreateDatabase(DatabaseOptions options, ILogger logger)
            => new MySqlDatabase(ConnectionString, options, logger);

        public IDatabaseBuilder AddDatabase(IServiceCollection services, string? name, Action<DatabaseOptions> configure, IIdentifierGenerator? identifierGenerator = null)
            => AddMySqlDatabase(services, name, configure, identifierGenerator);

        internal static IDatabaseBuilder AddMySqlDatabase(IServiceCollection services, string? name, Action<DatabaseOptions> configure, IIdentifierGenerator? identifierGenerator)
        {
            Func<IServiceProvider, DerivedMySqlCommandBuilder> builder = _ => new DerivedMySqlCommandBuilder(identifierGenerator);

            return name is null
                ? services.AddMySqlDatabase(configure, builder)
                : services.AddMySqlDatabase(name, configure, builder);
        }

        //Before any test of the assembly: the registry answers with the first builder that supports a
        //connection, and some linked tests call MySql.Register(), which would put the builder of the
        //library first if it ran before this.
        [ModuleInitializer]
        internal static void RegisterDerivedBuilder() => CommandBuilderFactory.Register(new DerivedMySqlCommandBuilder());

        public async ValueTask InitializeAsync()
        {
            await container.StartAsync();
            ConnectionString = container.GetConnectionString();
            BulkCopyConnectionString = new MySqlConnectionStringBuilder(ConnectionString) { AllowLoadLocalInfile = true }.ConnectionString;
            BulkCopy = new BulkCopyView(this);
        }

        public async ValueTask DisposeAsync() => await container.DisposeAsync();

        /// <summary>
        ///     Makes a second database and lets the user of the connection string work in it. That user
        ///     owns one database only, so this is done as root, which shares its password.
        /// </summary>
        public async Task EnsureDatabase(string name)
        {
            var root = new MySqlConnectionStringBuilder(ConnectionString) { UserID = "root" };
            await using var connection = await OpenAsync(root.ConnectionString);
            await using var command = connection.CreateCommand();
            var user = new MySqlConnectionStringBuilder(ConnectionString).UserID;
            command.CommandText = $"CREATE DATABASE IF NOT EXISTS `{name}`; GRANT ALL ON `{name}`.* TO '{user}'@'%'";
            await command.ExecuteNonQueryAsync();
        }

        /// <summary>A new open connection, so a test that leaves a transaction open cannot poison the next.</summary>
        public Task<DbConnection> OpenAsync() => OpenAsync(ConnectionString);

        internal static async Task<DbConnection> OpenAsync(string connectionString)
        {
            var connection = new MySqlConnection(connectionString);
            await connection.OpenAsync();
            return connection;
        }

        //The shared tests take an IDatabaseFixture; this one answers with the bulk copy connection
        //string everywhere the server is reached, and the container's answers for the rest.
        private sealed class BulkCopyView(MySqlFixture inner) : IDatabaseFixture
        {
            public string ConnectionString => inner.BulkCopyConnectionString;

            public Task<DbConnection> OpenAsync() => MySqlFixture.OpenAsync(inner.BulkCopyConnectionString);

            public IDatabase CreateDatabase(DatabaseOptions options, ILogger logger)
                => new MySqlDatabase(inner.BulkCopyConnectionString, options, logger);

            public IDatabaseBuilder AddDatabase(IServiceCollection services, string? name, Action<DatabaseOptions> configure, IIdentifierGenerator? identifierGenerator = null)
                => MySqlFixture.AddMySqlDatabase(services, name, configure, identifierGenerator);

            public Type ConnectionType => inner.ConnectionType;

            public Type ServerExceptionType => inner.ServerExceptionType;

            public string CatalogScopeFilter => inner.CatalogScopeFilter;
        }
    }

    [CollectionDefinition(Name)]
    public sealed class MySqlTestGroup : ICollectionFixture<MySqlFixture>
    {
        public const string Name = "mysql";
    }
}
