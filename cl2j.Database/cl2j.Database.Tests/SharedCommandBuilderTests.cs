using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     A command builder carries the table mappings, handlers, type mappers and entity
    ///     configurations of one database, and its descriptors are kept for it: a factory that hands
    ///     the same instance to a second database is refused when that database is resolved.
    /// </summary>
    public class SharedCommandBuilderTests
    {
        private sealed class Parcel
        {
            public int Id { get; set; }
        }

        public enum Mapped
        {
            Neither,
            TheFirst,
            TheSecond,
        }

        public static TheoryData<string?, string?, Mapped> Pairs()
        {
            var pairs = new TheoryData<string?, string?, Mapped>();
            foreach (var mapped in Enum.GetValues<Mapped>())
            {
                pairs.Add(null, "reporting", mapped);
                pairs.Add("reporting", null, mapped);
                pairs.Add("orders", "reporting", mapped);
            }

            return pairs;
        }

        private static IDatabaseBuilder Register(IServiceCollection services, string? name, Func<ICommandBuilder> commandBuilder)
            => services.AddDatabaseProvider(
                name,
                options => options.ConnectionString = "recording",
                commandBuilder,
                (options, builder, logger) => new RecordingDatabase(builder, options, logger));

        private static IDatabase Database(IServiceProvider provider, string? name)
            => name is null ? provider.GetRequiredService<IDatabase>() : provider.GetRequiredKeyedService<IDatabase>(name);

        private static ICommandBuilder Builder(IServiceProvider provider, string? name)
            => name is null ? provider.GetRequiredService<ICommandBuilder>() : provider.GetRequiredKeyedService<ICommandBuilder>(name);

        private static string Select(ICommandBuilder builder) => builder.GetQueryStatement(typeof(Parcel)).Text;

        private static string Named(string? name) => name is null ? "the default database" : $"the database '{name}'";

        private static string Refusal(string? refused, string holder)
            => $"The command builder factory of {Named(refused)} returned the instance that {holder} already uses. The factory must return a new builder for each database.";

        [Theory]
        [MemberData(nameof(Pairs))]
        public void A_builder_one_database_uses_is_refused_for_another(string? first, string? second, Mapped mapped)
        {
            var shared = new TestProviderCommandBuilder();
            var services = new ServiceCollection();
            var one = Register(services, first, () => shared);
            var other = Register(services, second, () => shared);
            if (mapped == Mapped.TheFirst)
                one.MapTable<Parcel>("Mapped");
            if (mapped == Mapped.TheSecond)
                other.MapTable<Parcel>("Mapped");

            using var provider = services.BuildServiceProvider();
            Database(provider, first);
            var statement = Select(Builder(provider, first));

            var failure = Assert.Throws<InvalidOperationException>(() => Database(provider, second));

            Assert.Equal(Refusal(second, Named(first)), failure.Message);
            Assert.Throws<InvalidOperationException>(() => Builder(provider, second));
            //The first database is as it was.
            Assert.Same(shared, Builder(provider, first));
            Assert.Equal(statement, Select(shared));
            Assert.Equal(mapped == Mapped.TheFirst, statement.Contains("`Mapped`", StringComparison.Ordinal));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("reporting")]
        public void A_builder_is_refused_for_the_database_of_another_service_collection(string? name)
        {
            var shared = new TestProviderCommandBuilder();
            var first = new ServiceCollection();
            Register(first, name, () => shared);
            var second = new ServiceCollection();
            Register(second, name, () => shared).MapTable<Parcel>("Mapped");

            using var one = first.BuildServiceProvider();
            using var other = second.BuildServiceProvider();
            Database(one, name);

            var failure = Assert.Throws<InvalidOperationException>(() => Database(other, name));

            Assert.Equal(Refusal(name, $"{Named(name)} of another service collection"), failure.Message);
            Assert.DoesNotContain("`Mapped`", Select(shared), StringComparison.Ordinal);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("reporting")]
        public void A_database_resolved_again_and_again_keeps_its_builder(string? name)
        {
            var asked = 0;
            var services = new ServiceCollection();
            Register(services, name, () =>
            {
                ++asked;
                return new TestProviderCommandBuilder();
            });

            using var provider = services.BuildServiceProvider();
            var builder = Builder(provider, name);
            Database(provider, name);
            using (var scope = provider.CreateScope())
            {
                Database(scope.ServiceProvider, name);
                Assert.Same(builder, Builder(scope.ServiceProvider, name));
            }

            Assert.Equal(1, asked);
        }

        //One registration, built twice, is one database: the second provider asks the factory again.
        [Theory]
        [InlineData(null)]
        [InlineData("reporting")]
        public void A_service_collection_built_twice_may_give_its_database_the_same_builder(string? name)
        {
            var shared = new TestProviderCommandBuilder();
            var services = new ServiceCollection();
            Register(services, name, () => shared).MapTable<Parcel>("Mapped");

            using var one = services.BuildServiceProvider();
            using var other = services.BuildServiceProvider();
            Database(one, name);
            Database(other, name);

            Assert.Same(shared, Builder(one, name));
            Assert.Same(shared, Builder(other, name));
        }

        [Fact]
        public void Two_databases_with_a_builder_each_resolve()
        {
            var services = new ServiceCollection();
            Register(services, null, () => new TestProviderCommandBuilder());
            Register(services, "reporting", () => new TestProviderCommandBuilder()).MapTable<Parcel>("Mapped");

            using var provider = services.BuildServiceProvider();
            Database(provider, null);
            Database(provider, "reporting");

            Assert.DoesNotContain("`Mapped`", Select(Builder(provider, null)), StringComparison.Ordinal);
            Assert.Contains("`Mapped`", Select(Builder(provider, "reporting")), StringComparison.Ordinal);
        }
    }
}
