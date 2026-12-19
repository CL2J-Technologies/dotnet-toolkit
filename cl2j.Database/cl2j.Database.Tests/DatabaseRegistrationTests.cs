using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
using cl2j.Database.SqlServer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     The dependency injection path: what <c>AddSqlServerDatabase</c> (and through it
    ///     <c>AddDatabaseProvider</c>, which the other providers share) puts in the container, how a
    ///     bad configuration fails, and that two configurations coexist.
    /// </summary>
    public class DatabaseRegistrationTests
    {
        private const string ConnectionString = "Server=localhost;Database=Test";

        private static IHost BuildHost(Action<IServiceCollection> register)
            => new HostBuilder().ConfigureServices(register).Build();

        [Fact]
        public void The_default_database_is_registered_with_its_builder_and_options()
        {
            var services = new ServiceCollection();

            services.AddSqlServerDatabase(o => o.ConnectionString = ConnectionString);

            using var provider = services.BuildServiceProvider();
            Assert.IsType<SqlServerDatabase>(provider.GetRequiredService<IDatabase>());
            Assert.True(provider.GetRequiredService<ICommandBuilder>().Support(new Microsoft.Data.SqlClient.SqlConnection()));
            Assert.Equal(ConnectionString, provider.GetRequiredService<IOptions<DatabaseOptions>>().Value.ConnectionString);
        }

        [Fact]
        public void The_database_is_a_singleton()
        {
            var services = new ServiceCollection();
            services.AddSqlServerDatabase(o => o.ConnectionString = ConnectionString);

            using var provider = services.BuildServiceProvider();

            Assert.Same(provider.GetRequiredService<IDatabase>(), provider.GetRequiredService<IDatabase>());
        }

        [Fact]
        public void The_identifier_generator_given_to_the_registration_reaches_the_command_builder()
        {
            var generator = new FixedIdentifierGenerator("g");
            var services = new ServiceCollection();

            services.AddSqlServerDatabase(o => o.ConnectionString = ConnectionString, generator);

            using var provider = services.BuildServiceProvider();
            Assert.Same(generator, provider.GetRequiredService<ICommandBuilder>().IdentifierGenerator);
        }

        [Fact]
        public async Task A_missing_connection_string_stops_the_host_at_start()
        {
            using var host = BuildHost(s => s.AddSqlServerDatabase(_ => { }));

            var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync(TestContext.Current.CancellationToken));

            Assert.Contains(nameof(DatabaseOptions.ConnectionString), exception.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task A_blank_connection_string_stops_the_host_at_start()
        {
            using var host = BuildHost(s => s.AddSqlServerDatabase(o => o.ConnectionString = "  "));

            await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync(TestContext.Current.CancellationToken));
        }

        [Fact]
        public async Task An_invalid_log_level_or_a_negative_timeout_is_reported_with_every_failure()
        {
            using var host = BuildHost(s => s.AddSqlServerDatabase(o =>
            {
                o.ConnectionString = ConnectionString;
                o.TraceLevel = (LogLevel)99;
                o.ExceptionLevel = (LogLevel)(-4);
                o.BulkInsertTimeout = TimeSpan.FromSeconds(-1);
            }));

            var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync(TestContext.Current.CancellationToken));

            Assert.Equal(3, exception.Failures.Count());
            Assert.Contains(exception.Failures, f => f.Contains(nameof(DatabaseOptions.TraceLevel), StringComparison.Ordinal));
            Assert.Contains(exception.Failures, f => f.Contains(nameof(DatabaseOptions.ExceptionLevel), StringComparison.Ordinal));
            Assert.Contains(exception.Failures, f => f.Contains(nameof(DatabaseOptions.BulkInsertTimeout), StringComparison.Ordinal));
        }

        [Fact]
        public async Task A_valid_configuration_starts_the_host()
        {
            using var host = BuildHost(s => s.AddSqlServerDatabase(o => o.ConnectionString = ConnectionString));

            await host.StartAsync(TestContext.Current.CancellationToken);
            await host.StopAsync(TestContext.Current.CancellationToken);
        }

        [Fact]
        public async Task The_failure_names_the_database_that_is_misconfigured()
        {
            using var host = BuildHost(s =>
            {
                s.AddSqlServerDatabase(o => o.ConnectionString = ConnectionString);
                s.AddSqlServerDatabase("reporting", _ => { });
            });

            var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync(TestContext.Current.CancellationToken));

            Assert.Equal("reporting", exception.OptionsName);
            Assert.Contains("'reporting'", exception.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void An_invalid_configuration_also_fails_on_first_resolution_without_a_host()
        {
            var services = new ServiceCollection();
            services.AddSqlServerDatabase(_ => { });

            using var provider = services.BuildServiceProvider();

            Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IDatabase>());
        }

        [Fact]
        public void Two_configurations_coexist_with_their_own_builder_and_options()
        {
            var services = new ServiceCollection();
            services.AddSqlServerDatabase(
                o => { o.ConnectionString = "Server=a"; o.ExceptionLevel = LogLevel.Error; },
                new FixedIdentifierGenerator("primary"));
            services.AddSqlServerDatabase(
                "reporting",
                o => { o.ConnectionString = "Server=b"; o.TraceLevel = LogLevel.Debug; o.BulkInsertTimeout = TimeSpan.FromMinutes(5); },
                new FixedIdentifierGenerator("reporting"));

            using var provider = services.BuildServiceProvider();

            var primary = provider.GetRequiredService<IDatabase>();
            var reporting = provider.GetRequiredKeyedService<IDatabase>("reporting");
            Assert.NotSame(primary, reporting);

            var monitor = provider.GetRequiredService<IOptionsMonitor<DatabaseOptions>>();
            Assert.Equal("Server=a", monitor.CurrentValue.ConnectionString);
            Assert.Equal(LogLevel.Error, monitor.CurrentValue.ExceptionLevel);
            Assert.Equal("Server=b", monitor.Get("reporting").ConnectionString);
            Assert.Equal(LogLevel.Debug, monitor.Get("reporting").TraceLevel);
            Assert.Equal(TimeSpan.FromMinutes(5), monitor.Get("reporting").BulkInsertTimeout);
            Assert.Null(monitor.CurrentValue.BulkInsertTimeout);

            Assert.Equal("primary", provider.GetRequiredService<ICommandBuilder>().IdentifierGenerator.GenerateKey(null!));
            Assert.Equal("reporting", provider.GetRequiredKeyedService<ICommandBuilder>("reporting").IdentifierGenerator.GenerateKey(null!));
        }

        [Fact]
        public void Two_named_databases_resolve_separately_and_a_third_name_is_unknown()
        {
            var services = new ServiceCollection();
            services.AddSqlServerDatabase("a", o => o.ConnectionString = "Server=a");
            services.AddSqlServerDatabase("b", o => o.ConnectionString = "Server=b");

            using var provider = services.BuildServiceProvider();

            Assert.NotSame(provider.GetRequiredKeyedService<IDatabase>("a"), provider.GetRequiredKeyedService<IDatabase>("b"));
            Assert.Null(provider.GetKeyedService<IDatabase>("c"));
            Assert.Null(provider.GetService<IDatabase>());
        }

        [Fact]
        public void The_database_builder_exposes_the_services_and_the_name()
        {
            var services = new ServiceCollection();

            var unnamed = services.AddSqlServerDatabase(o => o.ConnectionString = ConnectionString);
            var named = services.AddSqlServerDatabase("other", o => o.ConnectionString = ConnectionString);

            Assert.Same(services, unnamed.Services);
            Assert.Null(unnamed.Name);
            Assert.Equal("other", named.Name);
        }

        [Fact]
        public void Registering_the_same_name_twice_is_refused()
        {
            var services = new ServiceCollection();
            services.AddSqlServerDatabase("a", o => o.ConnectionString = ConnectionString);
            services.AddSqlServerDatabase(o => o.ConnectionString = ConnectionString);

            var named = Assert.Throws<InvalidOperationException>(() => services.AddSqlServerDatabase("a", o => o.ConnectionString = ConnectionString));
            var unnamed = Assert.Throws<InvalidOperationException>(() => services.AddSqlServerDatabase(o => o.ConnectionString = ConnectionString));

            Assert.Contains("'a'", named.Message, StringComparison.Ordinal);
            Assert.Contains("name", unnamed.Message, StringComparison.OrdinalIgnoreCase);
        }

        [Theory]
        [InlineData("")]
        [InlineData("  ")]
        public void A_blank_name_is_refused(string name)
        {
            var services = new ServiceCollection();

            Assert.Throws<ArgumentException>(() => services.AddSqlServerDatabase(name, o => o.ConnectionString = ConnectionString));
        }

        [Fact]
        public void The_arguments_are_checked()
        {
            var services = new ServiceCollection();

            Assert.Throws<ArgumentNullException>(() => services.AddSqlServerDatabase(null!));
            Assert.Throws<ArgumentNullException>(() => ((IServiceCollection)null!).AddSqlServerDatabase(_ => { }));
            Assert.Throws<ArgumentNullException>(() => services.AddDatabaseProvider(null, _ => { }, null!, (_, _, _) => null!));
            Assert.Throws<ArgumentNullException>(() => services.AddDatabaseProvider(null, _ => { }, () => null!, null!));
        }

        [Fact]
        public void The_database_logs_through_the_logger_factory_of_the_container()
        {
            var logger = new CapturingLogger();
            var services = new ServiceCollection();
            services.AddSingleton<ILoggerFactory>(new FixedLoggerFactory(logger));
            services.AddSqlServerDatabase(o => o.ConnectionString = ConnectionString);

            using var provider = services.BuildServiceProvider();
            var database = provider.GetRequiredService<IDatabase>();

            Assert.Same(logger, LoggerOf(database));
        }

        [Fact]
        public void The_database_logs_through_a_bare_logger_when_the_container_has_no_logger_factory()
        {
            var logger = new CapturingLogger();
            var services = new ServiceCollection();
            services.AddSingleton<ILogger>(logger);
            services.AddSqlServerDatabase(o => o.ConnectionString = ConnectionString);
            //The registration adds the standard logging services, whose factory comes first.
            services.RemoveAll<ILoggerFactory>();

            using var provider = services.BuildServiceProvider();
            var database = provider.GetRequiredService<IDatabase>();

            Assert.Null(provider.GetService<ILoggerFactory>());
            Assert.Same(logger, LoggerOf(database));
        }

        //The logger a BaseDatabase holds, which is protected: read through a derived probe.
        private static ILogger LoggerOf(IDatabase database)
            => (ILogger)typeof(BaseDatabase).GetField("logger", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(database)!;

        private sealed class FixedIdentifierGenerator(string key) : IIdentifierGenerator
        {
            public string GenerateKey(Descriptors.ColumnDescriptor columnDescriptor) => key;
        }

        private sealed class CapturingLogger : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
            }
        }

        private sealed class FixedLoggerFactory(ILogger logger) : ILoggerFactory
        {
            public void AddProvider(ILoggerProvider provider)
            {
            }

            public ILogger CreateLogger(string categoryName) => logger;

            public void Dispose()
            {
            }
        }
    }
}
