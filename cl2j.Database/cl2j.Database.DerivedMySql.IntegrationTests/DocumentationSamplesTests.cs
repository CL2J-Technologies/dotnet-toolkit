using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
using cl2j.Database.Testing.DerivedMySql;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cl2j.Database.MySql.IntegrationTests
{
    /// <summary>
    ///     The registration of a derived builder as <c>implementing-a-provider.md</c> and
    ///     <c>extending.md</c> show it. A sample changed in a page is changed here, and the other way
    ///     round. No server is reached.
    /// </summary>
    public class DocumentationSamplesTests
    {
        private static void RegisterOne(IServiceCollection services, string connectionString)
        {
            //sample: Extending19
            services.AddMySqlDatabase(o => o.ConnectionString = connectionString,
                _ => new DerivedMySqlCommandBuilder());
            //end sample
        }

        private static void Register(IServiceCollection services, string connectionString, string reportingConnectionString)
        {
            //sample: ProvidersImplementingAProvider2
            services.AddMySqlDatabase(o => o.ConnectionString = connectionString,
                _ => new DerivedMySqlCommandBuilder());

            services.AddMySqlDatabase("reporting", o => o.ConnectionString = reportingConnectionString,
                _ => new DerivedMySqlCommandBuilder());
            //end sample
        }

        [Fact]
        public void The_registration_of_the_extending_page_gives_the_database_a_derived_builder()
        {
            var services = new ServiceCollection();
            RegisterOne(services, "Server=localhost;Database=app");

            using var provider = services.BuildServiceProvider();
            Assert.IsType<DerivedMySqlCommandBuilder>(provider.GetRequiredService<ICommandBuilder>());
        }

        [Fact]
        public void The_registrations_of_the_pages_give_each_database_a_derived_builder_of_its_own()
        {
            var services = new ServiceCollection();
            Register(services, "Server=localhost;Database=app", "Server=localhost;Database=reporting");

            using var provider = services.BuildServiceProvider();
            var builder = provider.GetRequiredService<ICommandBuilder>();
            var reporting = provider.GetRequiredKeyedService<ICommandBuilder>("reporting");

            Assert.IsType<DerivedMySqlCommandBuilder>(builder);
            Assert.IsType<DerivedMySqlCommandBuilder>(reporting);
            Assert.NotSame(builder, reporting);
            Assert.IsType<MySqlDatabase>(provider.GetRequiredService<IDatabase>());
        }
    }
}
