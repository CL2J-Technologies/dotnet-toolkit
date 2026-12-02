using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using Xunit;

namespace cl2j.Database.PostgreSql.Tests
{
    /// <summary>What <c>AddPostgreSqlDatabase</c> puts in the container. The shared behaviour is covered with the SQL Server provider; this pins what is specific to PostgreSQL.</summary>
    public class PostgreSqlRegistrationTests
    {
        private const string ConnectionString = "Host=localhost;Database=test";

        [Fact]
        public void The_registration_provides_the_postgresql_database_and_builder()
        {
            var services = new ServiceCollection();

            services.AddPostgreSqlDatabase(o => o.ConnectionString = ConnectionString);

            using var provider = services.BuildServiceProvider();
            Assert.IsType<PostgreSqlDatabase>(provider.GetRequiredService<IDatabase>());
            Assert.True(provider.GetRequiredService<ICommandBuilder>().Support(new NpgsqlConnection()));
            Assert.Equal(ConnectionString, provider.GetRequiredService<IOptions<DatabaseOptions>>().Value.ConnectionString);
        }

        [Fact]
        public void A_named_registration_is_resolved_by_its_key()
        {
            var services = new ServiceCollection();

            services.AddPostgreSqlDatabase("reporting", o => o.ConnectionString = ConnectionString);

            using var provider = services.BuildServiceProvider();
            Assert.IsType<PostgreSqlDatabase>(provider.GetRequiredKeyedService<IDatabase>("reporting"));
            Assert.Null(provider.GetService<IDatabase>());
        }

        [Fact]
        public void A_blank_name_is_refused()
        {
            var services = new ServiceCollection();

            Assert.Throws<ArgumentException>(() => services.AddPostgreSqlDatabase(" ", o => o.ConnectionString = ConnectionString));
        }
    }
}
