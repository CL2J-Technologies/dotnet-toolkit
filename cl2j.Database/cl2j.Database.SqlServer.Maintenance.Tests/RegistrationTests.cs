using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace cl2j.Database.SqlServer.Maintenance.Tests
{
    public class RegistrationTests
    {
        private const string Secret = "S3cret-never-shown";
        private const string ConnectionString = $"Server=nowhere;Database=db;User Id=u;Password={Secret}";

        private sealed record Setting(string Value);

        [Fact]
        public void The_options_have_the_defaults_of_the_specification()
        {
            var services = new ServiceCollection();
            services.AddSqlServerMaintenance(o => o.ConnectionString = ConnectionString);
            using var provider = services.BuildServiceProvider();

            var options = provider.GetRequiredService<IOptions<SqlServerMaintenanceOptions>>().Value;

            Assert.Equal(TimeSpan.FromMinutes(25), options.TimeBudget);
            Assert.False(options.DryRun);
            Assert.Equal(1000, options.StatisticsMinModifications);
            Assert.Equal(1, options.StatisticsMinModifiedPercent);
            Assert.Equal(128, options.StatisticsFullScanMaxSizeMB);
            Assert.Equal(1000, options.IndexMinPages);
            Assert.Equal(75, options.IndexMinFullnessPercent);
            Assert.Equal(90, options.IndexFillFactor);
            Assert.Equal(1024, options.IndexMaxSizeMB);
            Assert.Equal(60, options.IndexRebuildMBPerMinute);
            Assert.Equal(TimeSpan.FromMinutes(5), options.IndexLockWait);
            Assert.False(options.AllowOfflineRebuild);
        }

        [Fact]
        public void The_default_maintenance_is_registered_once_as_a_singleton()
        {
            var services = new ServiceCollection();
            services.AddSqlServerMaintenance(o => o.ConnectionString = ConnectionString);
            using var provider = services.BuildServiceProvider();

            Assert.Same(provider.GetRequiredService<ISqlServerMaintenance>(), provider.GetRequiredService<ISqlServerMaintenance>());
        }

        [Fact]
        public void A_named_maintenance_resolves_by_its_key_with_its_own_options()
        {
            var services = new ServiceCollection();
            services.AddSqlServerMaintenance(o => o.ConnectionString = ConnectionString)
                .AddSqlServerMaintenance("reporting", o =>
                {
                    o.ConnectionString = ConnectionString;
                    o.IndexFillFactor = 100;
                });
            using var provider = services.BuildServiceProvider();

            var named = provider.GetRequiredKeyedService<ISqlServerMaintenance>("reporting");

            Assert.NotSame(provider.GetRequiredService<ISqlServerMaintenance>(), named);
            var options = provider.GetRequiredService<IOptionsMonitor<SqlServerMaintenanceOptions>>();
            Assert.Equal(100, options.Get("reporting").IndexFillFactor);
            Assert.Equal(90, options.CurrentValue.IndexFillFactor);
        }

        [Fact]
        public void The_options_can_be_read_from_the_services()
        {
            var services = new ServiceCollection();
            services.AddSingleton(new Setting(ConnectionString));
            services.AddSqlServerMaintenance((sp, o) => o.ConnectionString = sp.GetRequiredService<Setting>().Value);
            services.AddSqlServerMaintenance("other", (sp, o) => o.ConnectionString = sp.GetRequiredService<Setting>().Value + ";Encrypt=true");
            using var provider = services.BuildServiceProvider();

            var options = provider.GetRequiredService<IOptionsMonitor<SqlServerMaintenanceOptions>>();

            Assert.Equal(ConnectionString, options.CurrentValue.ConnectionString);
            Assert.EndsWith(";Encrypt=true", options.Get("other").ConnectionString, StringComparison.Ordinal);
            Assert.NotNull(provider.GetRequiredService<ISqlServerMaintenance>());
            Assert.NotNull(provider.GetRequiredKeyedService<ISqlServerMaintenance>("other"));
        }

        [Theory]
        [InlineData("")]
        [InlineData("  ")]
        public void A_name_cannot_be_blank(string name)
        {
            var services = new ServiceCollection();

            Assert.Throws<ArgumentException>(() => services.AddSqlServerMaintenance(name, o => { }));
            Assert.Throws<ArgumentException>(() => services.AddSqlServerMaintenance(name, (sp, o) => { }));
        }

        [Fact]
        public void A_missing_argument_is_refused()
        {
            var services = new ServiceCollection();

            Assert.Throws<ArgumentNullException>(() => services.AddSqlServerMaintenance((Action<SqlServerMaintenanceOptions>)null!));
            Assert.Throws<ArgumentNullException>(() => services.AddSqlServerMaintenance((Action<IServiceProvider, SqlServerMaintenanceOptions>)null!));
            Assert.Throws<ArgumentNullException>(() => ((IServiceCollection)null!).AddSqlServerMaintenance(o => { }));
        }

        [Fact]
        public void The_same_name_cannot_be_registered_twice()
        {
            var services = new ServiceCollection();
            services.AddSqlServerMaintenance(o => { }).AddSqlServerMaintenance("a", o => { });

            var first = Assert.Throws<InvalidOperationException>(() => services.AddSqlServerMaintenance(o => { }));
            var second = Assert.Throws<InvalidOperationException>(() => services.AddSqlServerMaintenance("a", o => { }));

            Assert.Contains("already registered", first.Message, StringComparison.Ordinal);
            Assert.Contains("'a'", second.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task The_host_starts_with_valid_options()
        {
            using var host = HostWith(o => o.ConnectionString = ConnectionString);

            await host.StartAsync(TestContext.Current.CancellationToken);
        }

        [Theory]
        [InlineData(nameof(SqlServerMaintenanceOptions.ConnectionString), "")]
        [InlineData(nameof(SqlServerMaintenanceOptions.TimeBudget), "00:00:00")]
        [InlineData(nameof(SqlServerMaintenanceOptions.TimeBudget), "-00:01:00")]
        [InlineData(nameof(SqlServerMaintenanceOptions.TimeBudget), "25.00:00:00")]
        [InlineData(nameof(SqlServerMaintenanceOptions.StatisticsMinModifications), "0")]
        [InlineData(nameof(SqlServerMaintenanceOptions.StatisticsMinModifiedPercent), "0")]
        [InlineData(nameof(SqlServerMaintenanceOptions.StatisticsMinModifiedPercent), "101")]
        [InlineData(nameof(SqlServerMaintenanceOptions.StatisticsFullScanMaxSizeMB), "0")]
        [InlineData(nameof(SqlServerMaintenanceOptions.IndexMinPages), "0")]
        [InlineData(nameof(SqlServerMaintenanceOptions.IndexMinFullnessPercent), "0")]
        [InlineData(nameof(SqlServerMaintenanceOptions.IndexMinFullnessPercent), "90")]
        [InlineData(nameof(SqlServerMaintenanceOptions.IndexMinFullnessPercent), "101")]
        [InlineData(nameof(SqlServerMaintenanceOptions.IndexFillFactor), "0")]
        [InlineData(nameof(SqlServerMaintenanceOptions.IndexFillFactor), "101")]
        [InlineData(nameof(SqlServerMaintenanceOptions.IndexMaxSizeMB), "0")]
        [InlineData(nameof(SqlServerMaintenanceOptions.IndexRebuildMBPerMinute), "-1")]
        [InlineData(nameof(SqlServerMaintenanceOptions.IndexLockWait), "-00:00:01")]
        [InlineData(nameof(SqlServerMaintenanceOptions.IndexLockWait), "25.00:00:00")]
        public async Task The_host_does_not_start_with_an_invalid_value(string property, string value)
        {
            using var host = HostWith(o =>
            {
                o.ConnectionString = ConnectionString;
                Set(o, property, value);
            });

            var error = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync(TestContext.Current.CancellationToken));

            Assert.Contains(property, error.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(Secret, error.Message, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData(nameof(SqlServerMaintenanceOptions.TimeBudget), "24.00:00:00")]
        [InlineData(nameof(SqlServerMaintenanceOptions.StatisticsMinModifications), "1")]
        [InlineData(nameof(SqlServerMaintenanceOptions.StatisticsMinModifiedPercent), "100")]
        [InlineData(nameof(SqlServerMaintenanceOptions.IndexMinFullnessPercent), "89")]
        [InlineData(nameof(SqlServerMaintenanceOptions.IndexFillFactor), "100")]
        [InlineData(nameof(SqlServerMaintenanceOptions.IndexFillFactor), "76")]
        [InlineData(nameof(SqlServerMaintenanceOptions.IndexLockWait), "00:00:00")]
        public async Task The_host_starts_with_a_value_at_the_limit(string property, string value)
        {
            using var host = HostWith(o =>
            {
                o.ConnectionString = ConnectionString;
                Set(o, property, value);
            });

            await host.StartAsync(TestContext.Current.CancellationToken);
        }

        [Fact]
        public async Task Every_reason_is_given_at_once_with_the_name()
        {
            var builder = Host.CreateApplicationBuilder();
            builder.Services.AddSqlServerMaintenance("nightly", o =>
            {
                o.TimeBudget = TimeSpan.Zero;
                o.IndexMaxSizeMB = 0;
            });
            using var host = builder.Build();

            var error = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync(TestContext.Current.CancellationToken));

            Assert.Equal(3, error.Failures.Count());
            Assert.All(error.Failures, failure => Assert.Contains("'nightly'", failure, StringComparison.Ordinal));
        }

        private static IHost HostWith(Action<SqlServerMaintenanceOptions> configure)
        {
            var builder = Host.CreateApplicationBuilder();
            builder.Services.AddSqlServerMaintenance(configure);
            return builder.Build();
        }

        private static void Set(SqlServerMaintenanceOptions options, string property, string value)
        {
            var info = typeof(SqlServerMaintenanceOptions).GetProperty(property)!;
            info.SetValue(options, info.PropertyType == typeof(TimeSpan)
                ? TimeSpan.Parse(value, System.Globalization.CultureInfo.InvariantCulture)
                : Convert.ChangeType(value, info.PropertyType, System.Globalization.CultureInfo.InvariantCulture));
        }
    }
}
