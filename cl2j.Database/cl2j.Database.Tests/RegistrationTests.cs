using cl2j.Database.Databases;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     Wiring: what <c>AddDatabase</c> registers.
    /// </summary>
    public class RegistrationTests
    {
        [Fact]
        public void AddDatabase_registers_options_that_can_be_resolved()
        {
            var services = new ServiceCollection();

            services.AddDatabase();

            using var provider = services.BuildServiceProvider();
            var options = provider.GetService<IOptions<DatabaseOptions>>();

            Assert.NotNull(options);
            Assert.Equal(LogLevel.Trace, options.Value.TraceLevel);
        }

        [Fact]
        public void AddDatabase_applies_the_configuration_it_is_given()
        {
            var services = new ServiceCollection();

            services.AddDatabase(o => o.BulkInsertTimeout = TimeSpan.FromSeconds(90));

            using var provider = services.BuildServiceProvider();
            var options = provider.GetRequiredService<IOptions<DatabaseOptions>>();

            Assert.Equal(TimeSpan.FromSeconds(90), options.Value.BulkInsertTimeout);
        }

        [Fact]
        public void AddDatabase_runs_the_extra_registration_callback()
        {
            var services = new ServiceCollection();
            var called = false;

            services.AddDatabase(register: _ => called = true);

            Assert.True(called);
        }
    }
}
