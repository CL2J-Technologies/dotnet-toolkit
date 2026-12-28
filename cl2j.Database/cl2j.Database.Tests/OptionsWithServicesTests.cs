using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
using cl2j.Database.MySql;
using cl2j.Database.PostgreSql;
using cl2j.Database.SqlServer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     The options of a database set with the <see cref="IServiceProvider"/>, so that a value of
    ///     <see cref="IConfiguration"/> is read when the database is first needed, not when it is
    ///     registered: the optional read replica of an application is the case, a database whose
    ///     connection string may or may not be configured.
    /// </summary>
    public class OptionsWithServicesTests
    {
        private const string Primary = "Server=primary;Database=Test";
        private const string Replica = "Server=replica;Database=Test";

        //The configuration is filled after the registration: what the registration code could not read.
        private static ConfigurationManager Configuration(IServiceCollection services)
        {
            var configuration = new ConfigurationManager();
            services.AddSingleton<IConfiguration>(configuration);
            return configuration;
        }

        public static TheoryData<string> Providers => ["SqlServer", "MySql", "PostgreSql"];

        private static void Add(IServiceCollection services, string provider, string? name, Action<IServiceProvider, DatabaseOptions> configure)
        {
            switch (provider, name)
            {
                case ("SqlServer", null): services.AddSqlServerDatabase(configure); break;
                case ("SqlServer", _): services.AddSqlServerDatabase(name, configure); break;
                case ("MySql", null): services.AddMySqlDatabase(configure); break;
                case ("MySql", _): services.AddMySqlDatabase(name, configure); break;
                case ("PostgreSql", null): services.AddPostgreSqlDatabase(configure); break;
                default: services.AddPostgreSqlDatabase(name!, configure); break;
            }
        }

        [Theory]
        [MemberData(nameof(Providers))]
        public void A_value_of_the_configuration_read_at_resolution_is_the_connection_string(string provider)
        {
            var services = new ServiceCollection();
            var configuration = Configuration(services);
            Add(services, provider, null, (sp, o) => o.ConnectionString = sp.GetRequiredService<IConfiguration>()["Databases:Main"]);
            configuration["Databases:Main"] = Primary;

            using var serviceProvider = services.BuildServiceProvider();

            Assert.NotNull(serviceProvider.GetRequiredService<IDatabase>());
            Assert.Equal(Primary, serviceProvider.GetRequiredService<IOptionsMonitor<DatabaseOptions>>().CurrentValue.ConnectionString);
        }

        [Theory]
        [MemberData(nameof(Providers))]
        public void An_optional_replica_takes_the_primary_until_its_connection_string_is_configured(string provider)
        {
            var services = new ServiceCollection();
            var configuration = Configuration(services);
            Add(services, provider, null, (sp, o) => o.ConnectionString = sp.GetRequiredService<IConfiguration>()["Databases:Main"]);
            //The options are validated at start, so a replica that is not configured reads the primary.
            Add(services, provider, "replica", (sp, o) =>
            {
                var settings = sp.GetRequiredService<IConfiguration>();
                o.ConnectionString = settings["Databases:ReadOnly"] ?? settings["Databases:Main"];
            });
            configuration["Databases:Main"] = Primary;

            using (var unconfigured = services.BuildServiceProvider())
            {
                Assert.NotNull(unconfigured.GetRequiredKeyedService<IDatabase>("replica"));
                Assert.Equal(Primary, unconfigured.GetRequiredService<IOptionsMonitor<DatabaseOptions>>().Get("replica").ConnectionString);
            }

            //The value arrives after the registration, and is read when the database is resolved.
            configuration["Databases:ReadOnly"] = Replica;
            using var configured = services.BuildServiceProvider();
            Assert.NotNull(configured.GetRequiredKeyedService<IDatabase>("replica"));
            var options = configured.GetRequiredService<IOptionsMonitor<DatabaseOptions>>();
            Assert.Equal(Replica, options.Get("replica").ConnectionString);
            Assert.Equal(Primary, options.CurrentValue.ConnectionString);
        }

        [Fact]
        public void The_options_are_made_once_when_the_database_is_first_resolved()
        {
            var services = new ServiceCollection();
            var calls = 0;
            services.AddSqlServerDatabase((_, o) =>
            {
                ++calls;
                o.ConnectionString = Primary;
            });

            using var provider = services.BuildServiceProvider();
            Assert.Equal(0, calls);

            provider.GetRequiredService<IDatabase>();
            provider.GetRequiredService<IDatabase>();
            _ = provider.GetRequiredService<IOptionsMonitor<DatabaseOptions>>().CurrentValue;

            Assert.Equal(1, calls);
        }

        [Fact]
        public void The_service_provider_given_is_the_one_of_the_application()
        {
            var services = new ServiceCollection();
            services.AddSingleton(new Marker("here"));
            IServiceProvider? seen = null;
            services.AddSqlServerDatabase("named", (sp, o) =>
            {
                seen = sp;
                o.ConnectionString = sp.GetRequiredService<Marker>().Value == "here" ? Primary : null;
            });

            using var provider = services.BuildServiceProvider();
            provider.GetRequiredKeyedService<IDatabase>("named");

            Assert.Equal(Primary, provider.GetRequiredService<IOptionsMonitor<DatabaseOptions>>().Get("named").ConnectionString);
            Assert.NotNull(seen);
        }

        [Fact]
        public async Task A_missing_connection_string_still_stops_the_host_at_start()
        {
            using var host = new HostBuilder().ConfigureServices(s => s.AddSqlServerDatabase("late", (_, _) => { })).Build();

            var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync(TestContext.Current.CancellationToken));

            Assert.Equal("late", exception.OptionsName);
        }

        [Fact]
        public void A_null_configure_is_refused()
        {
            var services = new ServiceCollection();

            Assert.Throws<ArgumentNullException>(() => services.AddSqlServerDatabase((Action<IServiceProvider, DatabaseOptions>)null!));
            Assert.Throws<ArgumentNullException>(() => services.AddMySqlDatabase("a", (Action<IServiceProvider, DatabaseOptions>)null!));
            Assert.Throws<ArgumentException>(() => services.AddPostgreSqlDatabase(" ", (_, _) => { }));
        }

        //What a call written before this overload existed still means: a lambda of one parameter, a
        //method group and a null each bind the Action<DatabaseOptions> form, never the new one.
        [Fact]
        public void A_call_that_never_had_the_service_provider_keeps_its_meaning()
        {
            var services = new ServiceCollection();
            services.AddSqlServerDatabase(o => o.ConnectionString = Primary);
            services.AddSqlServerDatabase("named", Configure);
            var others = new ServiceCollection();
            others.AddMySqlDatabase(Configure);
            others.AddPostgreSqlDatabase("named", o => o.ConnectionString = Primary);

            using var provider = services.BuildServiceProvider();
            using var otherProvider = others.BuildServiceProvider();

            Assert.Equal(Primary, provider.GetRequiredService<IOptionsMonitor<DatabaseOptions>>().Get("named").ConnectionString);
            Assert.Equal(Primary, otherProvider.GetRequiredService<IOptionsMonitor<DatabaseOptions>>().Get("named").ConnectionString);
            Assert.Equal(Primary, otherProvider.GetRequiredService<IOptionsMonitor<DatabaseOptions>>().CurrentValue.ConnectionString);
            Assert.Throws<ArgumentNullException>(() => services.AddPostgreSqlDatabase("other", null!));
        }

        private sealed class DerivedSqlServer : SqlServerCommandBuilder;

        private sealed class DerivedMySql : MySqlCommandBuilder;

        private sealed class DerivedPostgreSql : PostgreSqlCommandBuilder;

        private static IDatabaseBuilder AddDerived(IServiceCollection services, string provider, string? name, Action<IServiceProvider, DatabaseOptions> configure) => (provider, name) switch
        {
            ("SqlServer", null) => services.AddSqlServerDatabase(configure, _ => new DerivedSqlServer()),
            ("SqlServer", _) => services.AddSqlServerDatabase(name, configure, _ => new DerivedSqlServer()),
            ("MySql", null) => services.AddMySqlDatabase(configure, _ => new DerivedMySql()),
            ("MySql", _) => services.AddMySqlDatabase(name, configure, _ => new DerivedMySql()),
            (_, null) => services.AddPostgreSqlDatabase(configure, _ => new DerivedPostgreSql()),
            _ => services.AddPostgreSqlDatabase(name, configure, _ => new DerivedPostgreSql()),
        };

        public static TheoryData<string, string?> DerivedRegistrations => new()
        {
            { "SqlServer", null }, { "SqlServer", "other" },
            { "MySql", null }, { "MySql", "other" },
            { "PostgreSql", null }, { "PostgreSql", "other" },
        };

        [Theory]
        [MemberData(nameof(DerivedRegistrations))]
        public void A_derived_builder_is_registered_with_options_set_with_the_service_provider(string provider, string? name)
        {
            var services = new ServiceCollection();
            var configuration = Configuration(services);
            AddDerived(services, provider, name, (sp, o) => o.ConnectionString = sp.GetRequiredService<IConfiguration>()["Databases:Main"]);
            configuration["Databases:Main"] = Primary;

            using var serviceProvider = services.BuildServiceProvider();
            var database = name is null ? serviceProvider.GetRequiredService<IDatabase>() : serviceProvider.GetRequiredKeyedService<IDatabase>(name);
            var builder = name is null ? serviceProvider.GetRequiredService<ICommandBuilder>() : serviceProvider.GetRequiredKeyedService<ICommandBuilder>(name);

            Assert.NotNull(database);
            Assert.Equal(provider switch { "SqlServer" => typeof(DerivedSqlServer), "MySql" => typeof(DerivedMySql), _ => typeof(DerivedPostgreSql) }, builder.GetType());
            Assert.Equal(Primary, serviceProvider.GetRequiredService<IOptionsMonitor<DatabaseOptions>>().Get(name ?? Options.DefaultName).ConnectionString);
        }

        [Fact]
        public void A_derived_builder_with_a_null_configure_or_factory_is_refused()
        {
            var services = new ServiceCollection();
            Action<IServiceProvider, DatabaseOptions> configure = (_, _) => { };

            Assert.Equal("configure", Assert.Throws<ArgumentNullException>(() => services.AddSqlServerDatabase(null!, _ => new DerivedSqlServer())).ParamName);
            Assert.Equal("builder", Assert.Throws<ArgumentNullException>(() => services.AddSqlServerDatabase<DerivedSqlServer>(configure, null!)).ParamName);
            Assert.Equal("builder", Assert.Throws<ArgumentNullException>(() => services.AddMySqlDatabase<DerivedMySql>("a", configure, null!)).ParamName);
            Assert.Equal("builder", Assert.Throws<ArgumentNullException>(() => services.AddPostgreSqlDatabase<DerivedPostgreSql>(configure, null!)).ParamName);
            Assert.Throws<ArgumentException>(() => services.AddMySqlDatabase(" ", configure, _ => new DerivedMySql()));
            Assert.Throws<ArgumentException>(() => services.AddPostgreSqlDatabase(" ", configure, _ => new DerivedPostgreSql()));
            Assert.Throws<ArgumentException>(() => services.AddSqlServerDatabase(" ", configure, _ => new DerivedSqlServer()));
        }

        //What a call written before the overload existed still means: a lambda of one parameter, a method
        //group and a bare null each bind the Action<DatabaseOptions> form, as before.
        [Fact]
        public void A_derived_call_that_never_had_the_service_provider_keeps_its_meaning()
        {
            var services = new ServiceCollection();
            services.AddSqlServerDatabase(o => o.ConnectionString = Primary, _ => new DerivedSqlServer());
            services.AddSqlServerDatabase("named", Configure, _ => new DerivedSqlServer());
            var others = new ServiceCollection();
            others.AddMySqlDatabase(Configure, _ => new DerivedMySql());
            others.AddPostgreSqlDatabase("named", o => o.ConnectionString = Primary, _ => new DerivedPostgreSql());

            using var provider = services.BuildServiceProvider();
            using var otherProvider = others.BuildServiceProvider();

            Assert.Equal(Primary, provider.GetRequiredService<IOptionsMonitor<DatabaseOptions>>().CurrentValue.ConnectionString);
            Assert.Equal(Primary, provider.GetRequiredService<IOptionsMonitor<DatabaseOptions>>().Get("named").ConnectionString);
            Assert.Equal(Primary, otherProvider.GetRequiredService<IOptionsMonitor<DatabaseOptions>>().CurrentValue.ConnectionString);
            Assert.Equal(Primary, otherProvider.GetRequiredService<IOptionsMonitor<DatabaseOptions>>().Get("named").ConnectionString);
            Assert.Throws<ArgumentNullException>(() => services.AddPostgreSqlDatabase("other", null!, _ => new DerivedPostgreSql()));
            Assert.Throws<ArgumentNullException>(() => services.AddMySqlDatabase(null!, _ => new DerivedMySql()));
        }

        private static void Configure(DatabaseOptions options) => options.ConnectionString = Primary;

        private sealed record Marker(string Value);
    }
}
