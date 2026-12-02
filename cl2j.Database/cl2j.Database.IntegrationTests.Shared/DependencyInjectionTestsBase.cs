using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     The dependency injection path against a real server: a provider registered with
    ///     <c>AddXxxDatabase</c>, resolved from a container, used end to end.
    ///
    ///     <para>
    ///     The rest of the suite reaches the server through the static registry the fixtures fill
    ///     in; this class is the one that goes through the container, so it is where "the
    ///     registration works for this provider" is proved rather than assumed. The registration
    ///     goes through <see cref="IDatabaseFixture.AddDatabase"/>, so no test here names a provider.
    ///     </para>
    /// </summary>
    public abstract class DependencyInjectionTestsBase(IDatabaseFixture fixture) : IAsyncLifetime
    {
        public async ValueTask InitializeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            await connection.DropTableIfExists(typeof(FacadeRow), TestContext.Current.CancellationToken);
            await connection.CreateTable<FacadeRow>();
        }

        public async ValueTask DisposeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            await connection.DropTableIfExists(typeof(FacadeRow), TestContext.Current.CancellationToken);
            GC.SuppressFinalize(this);
        }

        private static IHost BuildHost(Action<IServiceCollection> register)
            => new HostBuilder().ConfigureServices(register).Build();

        [Fact]
        public async Task A_database_resolved_from_the_container_inserts_and_reads_back()
        {
            using var host = BuildHost(services => fixture.AddDatabase(services, null, o => o.ConnectionString = fixture.ConnectionString));
            await host.StartAsync(TestContext.Current.CancellationToken);
            var database = host.Services.GetRequiredService<IDatabase>();

            var row = await database.Insert(new FacadeRow { Name = "through the container", Quantity = 5, Moment = DateTimeOffset.UtcNow });

            var read = await database.QuerySingle<FacadeRow>(new { row.Id });
            Assert.NotNull(read);
            Assert.Equal("through the container", read.Name);
            Assert.Equal(5, read.Quantity);
        }

        [Fact]
        public async Task A_connection_from_the_database_has_the_provider_connection_type()
        {
            using var host = BuildHost(services => fixture.AddDatabase(services, null, o => o.ConnectionString = fixture.ConnectionString));
            var database = host.Services.GetRequiredService<IDatabase>();

            await using var connection = await database.CreateConnection();

            Assert.IsType(fixture.ConnectionType, connection);
        }

        [Fact]
        public async Task The_connection_extensions_read_the_options_of_the_database_that_opened_the_connection()
        {
            //The two read different options on the static path; on this one the connection
            //carries the options of the database it came from.
            var timeout = TimeSpan.FromSeconds(123);
            using var host = BuildHost(services => fixture.AddDatabase(services, null, o =>
            {
                o.ConnectionString = fixture.ConnectionString;
                o.BulkInsertTimeout = timeout;
            }));
            var database = host.Services.GetRequiredService<IDatabase>();

            await using var connection = await database.CreateConnection();

            Assert.Equal(timeout, connection.GetDatabaseOptions().BulkInsertTimeout);
        }

        [Fact]
        public async Task Connection_extensions_called_on_a_connection_from_the_database_use_its_command_builder()
        {
            var generator = new PrefixedGenerator("own_");
            using var host = BuildHost(services => fixture.AddDatabase(services, null, o => o.ConnectionString = fixture.ConnectionString, generator));
            var database = host.Services.GetRequiredService<IDatabase>();
            await using var connection = await database.CreateConnection();

            var row = new FacadeRow { Name = "direct", Quantity = 1, Moment = DateTimeOffset.UtcNow };

            await connection.Insert(row);

            Assert.StartsWith("own_", row.Id, StringComparison.Ordinal);
        }

        [Fact]
        public async Task Two_named_configurations_coexist_with_their_own_identifier_generators()
        {
            using var host = BuildHost(services =>
            {
                fixture.AddDatabase(services, "alpha", o => o.ConnectionString = fixture.ConnectionString, new PrefixedGenerator("aa_"));
                fixture.AddDatabase(services, "beta", o => o.ConnectionString = fixture.ConnectionString, new PrefixedGenerator("bb_"));
            });
            await host.StartAsync(TestContext.Current.CancellationToken);
            var alpha = host.Services.GetRequiredKeyedService<IDatabase>("alpha");
            var beta = host.Services.GetRequiredKeyedService<IDatabase>("beta");

            var fromAlpha = await alpha.Insert(new FacadeRow { Name = "a", Quantity = 1, Moment = DateTimeOffset.UtcNow });
            var fromBeta = await beta.Insert(new FacadeRow { Name = "b", Quantity = 2, Moment = DateTimeOffset.UtcNow });

            Assert.NotSame(alpha, beta);
            Assert.StartsWith("aa_", fromAlpha.Id, StringComparison.Ordinal);
            Assert.StartsWith("bb_", fromBeta.Id, StringComparison.Ordinal);
            //Both reach the same server, so each sees the other's row.
            Assert.NotNull(await alpha.QuerySingle<FacadeRow>(new { fromBeta.Id }));
            Assert.NotNull(await beta.QuerySingle<FacadeRow>(new { fromAlpha.Id }));
        }

        [Fact]
        public async Task Two_configurations_keep_their_own_options()
        {
            using var host = BuildHost(services =>
            {
                fixture.AddDatabase(services, "short", o =>
                {
                    o.ConnectionString = fixture.ConnectionString;
                    o.BulkInsertTimeout = TimeSpan.FromSeconds(11);
                });
                fixture.AddDatabase(services, "long", o =>
                {
                    o.ConnectionString = fixture.ConnectionString;
                    o.BulkInsertTimeout = TimeSpan.FromSeconds(222);
                });
            });
            await using var shortConnection = await host.Services.GetRequiredKeyedService<IDatabase>("short").CreateConnection();
            await using var longConnection = await host.Services.GetRequiredKeyedService<IDatabase>("long").CreateConnection();

            Assert.Equal(TimeSpan.FromSeconds(11), shortConnection.GetDatabaseOptions().BulkInsertTimeout);
            Assert.Equal(TimeSpan.FromSeconds(222), longConnection.GetDatabaseOptions().BulkInsertTimeout);
        }

        [Fact]
        public async Task A_host_without_a_connection_string_fails_to_start()
        {
            using var host = BuildHost(services => fixture.AddDatabase(services, null, _ => { }));

            var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync(TestContext.Current.CancellationToken));

            Assert.Contains(nameof(DatabaseOptions.ConnectionString), exception.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task A_database_registered_for_one_name_fails_to_start_naming_it()
        {
            using var host = BuildHost(services => fixture.AddDatabase(services, "reporting", _ => { }));

            var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync(TestContext.Current.CancellationToken));

            Assert.Equal("reporting", exception.OptionsName);
        }

        private sealed class PrefixedGenerator(string prefix) : IIdentifierGenerator
        {
            public string GenerateKey(Descriptors.ColumnDescriptor columnDescriptor) => prefix + Guid.NewGuid().ToString("N");
        }
    }
}
