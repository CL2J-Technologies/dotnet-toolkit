using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
using cl2j.Database.Keys;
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
    ///     The rest of the suite uses the database its fixture creates; this class is the one that
    ///     goes through the container, so it is where "the registration works for this provider" is
    ///     proved rather than assumed. The registration goes through
    ///     <see cref="IDatabaseFixture.AddDatabase"/>, so no test here names a provider.
    ///     </para>
    /// </summary>
    public abstract class DependencyInjectionTestsBase(IDatabaseFixture fixture) : IAsyncLifetime
    {
        public async ValueTask InitializeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<FacadeRow>().DropTableIfExists(TestContext.Current.CancellationToken);
            await session.Table<FacadeRow>().CreateTable();
        }

        public async ValueTask DisposeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<FacadeRow>().DropTableIfExists(TestContext.Current.CancellationToken);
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

            var row = new FacadeRow { Name = "through the container", Quantity = 5, Moment = DateTimeOffset.UtcNow };
            await database.Table<FacadeRow>().Insert(row);

            var read = await database.Table<FacadeRow>().QuerySingle(new { row.Id });
            Assert.NotNull(read);
            Assert.Equal("through the container", read.Name);
            Assert.Equal(5, read.Quantity);
        }

        [Fact]
        public async Task A_connection_from_the_database_has_the_provider_connection_type()
        {
            using var host = BuildHost(services => fixture.AddDatabase(services, null, o => o.ConnectionString = fixture.ConnectionString));
            var database = host.Services.GetRequiredService<IDatabase>();

            await using var session = await database.OpenSession(TestContext.Current.CancellationToken);
            var connection = session.Connection;

            Assert.IsType(fixture.ConnectionType, connection);
        }

        [Fact]
        public async Task A_session_of_the_database_uses_its_command_builder()
        {
            using var host = BuildHost(services => fixture.AddDatabase(services, null, o => o.ConnectionString = fixture.ConnectionString)
                .Entity<FacadeRow>(e => e.Key(r => r.Id).Generated(new PrefixedStringKeyGenerator("own_"))));
            var database = host.Services.GetRequiredService<IDatabase>();
            await using var session = await database.OpenSession();

            var row = new FacadeRow { Name = "direct", Quantity = 1, Moment = DateTimeOffset.UtcNow };

            await session.Table<FacadeRow>().Insert(row);

            Assert.StartsWith("own_", row.Id, StringComparison.Ordinal);
        }

        [Fact]
        public async Task Two_named_configurations_coexist_with_their_own_key_generators()
        {
            using var host = BuildHost(services =>
            {
                fixture.AddDatabase(services, "alpha", o => o.ConnectionString = fixture.ConnectionString)
                    .Entity<FacadeRow>(e => e.Key(r => r.Id).Generated(new PrefixedStringKeyGenerator("aa_")));
                fixture.AddDatabase(services, "beta", o => o.ConnectionString = fixture.ConnectionString)
                    .Entity<FacadeRow>(e => e.Key(r => r.Id).Generated(new PrefixedStringKeyGenerator("bb_")));
            });
            await host.StartAsync(TestContext.Current.CancellationToken);
            var alpha = host.Services.GetRequiredKeyedService<IDatabase>("alpha");
            var beta = host.Services.GetRequiredKeyedService<IDatabase>("beta");

            var fromAlpha = new FacadeRow { Name = "a", Quantity = 1, Moment = DateTimeOffset.UtcNow };
            await alpha.Table<FacadeRow>().Insert(fromAlpha);
            var fromBeta = new FacadeRow { Name = "b", Quantity = 2, Moment = DateTimeOffset.UtcNow };
            await beta.Table<FacadeRow>().Insert(fromBeta);

            Assert.NotSame(alpha, beta);
            Assert.StartsWith("aa_", fromAlpha.Id, StringComparison.Ordinal);
            Assert.StartsWith("bb_", fromBeta.Id, StringComparison.Ordinal);
            //Both reach the same server, so each sees the other's row.
            Assert.NotNull(await alpha.Table<FacadeRow>().QuerySingle(new { fromBeta.Id }));
            Assert.NotNull(await beta.Table<FacadeRow>().QuerySingle(new { fromAlpha.Id }));
        }

        [Fact]
        public async Task Two_configurations_give_their_sessions_their_own_options()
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
            var shortDatabase = host.Services.GetRequiredKeyedService<IDatabase>("short");
            var longDatabase = host.Services.GetRequiredKeyedService<IDatabase>("long");
            await using var shortSession = await shortDatabase.OpenSession(TestContext.Current.CancellationToken);
            await using var longSession = await longDatabase.OpenSession(TestContext.Current.CancellationToken);

            Assert.Equal(TimeSpan.FromSeconds(11), ((DatabaseSession)shortSession).Context.Options.BulkInsertTimeout);
            Assert.Equal(TimeSpan.FromSeconds(222), ((DatabaseSession)longSession).Context.Options.BulkInsertTimeout);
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
    }
}
