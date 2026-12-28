using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Descriptors;
using cl2j.Database.Exceptions;
using cl2j.Database.Keys;
using cl2j.Database.SqlServer;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     Which instance of a key generator a database uses, and when it is made. A generator two
    ///     instances of could hand out the same key twice, so a database holds one instance per
    ///     generator type, made once:
    ///     <list type="bullet">
    ///         <item><c>Entity&lt;T&gt;().Key(...).Generated&lt;TGenerator&gt;()</c>: taken from the
    ///         service provider of the database (or made with its services) when the database is
    ///         created, and kept;</item>
    ///         <item><c>[Column(KeyGenerator = typeof(X))]</c>: made with the parameterless constructor
    ///         of <c>X</c>, never taken from the service provider.</item>
    ///     </list>
    /// </summary>
    public class KeyGeneratorInstanceTests
    {
        private const string ConnectionString = "Server=localhost;Database=Test";

        private static CancellationToken Token => TestContext.Current.CancellationToken;

        private static ServiceProvider Container(Action<IDatabaseBuilder>? configure = null, Action<IServiceCollection>? register = null)
        {
            var services = new ServiceCollection();
            var database = services.AddSqlServerDatabase(o => o.ConnectionString = ConnectionString);
            configure?.Invoke(database);
            register?.Invoke(services);
            return services.BuildServiceProvider();
        }

        private static SingleConnectionDatabase Connect(ICommandBuilder builder)
        {
            var connection = new RecordingDbConnection { ParameterFactory = () => new SqlParameter() };
            return new SingleConnectionDatabase(builder, connection);
        }

        private static IKeyGenerator GeneratorOf(Type type, ICommandBuilder builder)
            => TableDescriptorFactory.Create(type, builder.DatabaseFormatter).Keys.Single().KeyGenerator!;

        #region Generated<TGenerator>()

        [Fact]
        public async Task A_generator_type_named_in_code_is_one_instance_for_every_entity_and_insert_of_a_database()
        {
            using var provider = Container(b => b
                .Entity<KgConfiguredA>(e => e.Key(o => o.Id).Generated<KgActivatedGenerator>())
                .Entity<KgConfiguredB>(e => e.Key(o => o.Id).Generated<KgActivatedGenerator>()));
            var builder = provider.GetRequiredService<ICommandBuilder>();
            var database = Connect(builder);
            var first = new KgConfiguredA();
            var second = new KgConfiguredA();
            var third = new KgConfiguredB();

            await database.Table<KgConfiguredA>().Insert(first, Token);
            await database.Table<KgConfiguredA>().Insert(second, Token);
            await database.Table<KgConfiguredB>().Insert(third, Token);

            Assert.Same(GeneratorOf(typeof(KgConfiguredA), builder), GeneratorOf(typeof(KgConfiguredB), builder));
            Assert.Equal([1L, 2L, 3L], [first.Id, second.Id, third.Id]);
        }

        [Fact]
        public async Task A_registered_generator_type_named_in_code_is_resolved_once_when_the_database_is_created_and_kept()
        {
            var made = 0;
            var provider = Container(
                b => b
                    .Entity<KgConfiguredA>(e => e.Key(o => o.Id).Generated<KgActivatedGenerator>())
                    .Entity<KgConfiguredB>(e => e.Key(o => o.Id).Generated<KgActivatedGenerator>()),
                //Transient: the container would make a new one on every request.
                services => services.AddTransient(_ =>
                {
                    made++;
                    return new KgActivatedGenerator();
                }));

            Assert.Equal(0, made);
            var builder = provider.GetRequiredService<ICommandBuilder>();
            Assert.Equal(1, made);

            //The container is gone: the database keeps the instance it resolved.
            provider.Dispose();
            var database = Connect(builder);
            var first = new KgConfiguredA();
            var second = new KgConfiguredB();
            await database.Table<KgConfiguredA>().Insert(first, Token);
            await database.Table<KgConfiguredB>().Insert(second, Token);

            Assert.Equal(1, made);
            Assert.Equal([1L, 2L], [first.Id, second.Id]);
        }

        [Fact]
        public void A_generator_type_named_in_code_for_a_property_ignored_afterwards_is_not_resolved()
        {
            var made = 0;
            using var provider = Container(
                b => b.Entity<KgConfiguredA>(e =>
                {
                    e.Key(o => o.Id).Generated<KgActivatedGenerator>();
                    e.Ignore(o => o.Id);
                }),
                services => services.AddTransient(_ =>
                {
                    made++;
                    return new KgActivatedGenerator();
                }));

            var builder = provider.GetRequiredService<ICommandBuilder>();

            Assert.Equal(0, made);
            Assert.DoesNotContain(TableDescriptorFactory.Create(typeof(KgConfiguredA), builder.DatabaseFormatter).Columns, c => c.Name == "Id");
        }

        #endregion

        #region [Column(KeyGenerator = typeof(X))]

        [Fact]
        public async Task A_generator_named_on_the_attribute_is_one_instance_for_every_entity_and_insert_of_a_database()
        {
            using var provider = Container();
            var builder = provider.GetRequiredService<ICommandBuilder>();
            var database = Connect(builder);
            var first = new KgAttributeA();
            var second = new KgAttributeA();
            var third = new KgAttributeB();

            await database.Table<KgAttributeA>().Insert(first, Token);
            await database.Table<KgAttributeA>().Insert(second, Token);
            await database.Table<KgAttributeB>().Insert(third, Token);

            Assert.Same(GeneratorOf(typeof(KgAttributeA), builder), GeneratorOf(typeof(KgAttributeB), builder));
            Assert.Equal([1L, 2L, 3L], [first.Id, second.Id, third.Id]);
        }

        [Fact]
        public void A_generator_named_on_the_attribute_is_never_taken_from_the_service_provider()
        {
            var registered = new KgCountingGenerator();
            using var provider = Container(register: services => services.AddSingleton(registered));

            var generator = GeneratorOf(typeof(KgAttributeA), provider.GetRequiredService<ICommandBuilder>());

            Assert.IsType<KgCountingGenerator>(generator);
            Assert.NotSame(registered, generator);
        }

        [Fact]
        public void A_generator_named_on_the_attribute_without_a_parameterless_constructor_is_refused_even_when_registered()
        {
            using var provider = Container(register: services => services.AddSingleton(new KgNoConstructorGenerator(7)));
            var builder = provider.GetRequiredService<ICommandBuilder>();

            var exception = Assert.Throws<DatabaseException>(() => GeneratorOf(typeof(KgNoConstructorRow), builder));

            Assert.Contains("KgNoConstructorRow.Id", exception.Message, StringComparison.Ordinal);
            Assert.Contains(nameof(KgNoConstructorGenerator), exception.Message, StringComparison.Ordinal);
            Assert.Contains("parameterless constructor", exception.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void Two_databases_have_two_instances_of_a_generator_named_on_the_attribute()
        {
            var services = new ServiceCollection();
            services.AddSqlServerDatabase(o => o.ConnectionString = ConnectionString);
            services.AddSqlServerDatabase("second", o => o.ConnectionString = ConnectionString);
            using var provider = services.BuildServiceProvider();
            var first = provider.GetRequiredService<ICommandBuilder>();
            var second = provider.GetRequiredKeyedService<ICommandBuilder>("second");

            Assert.Same(GeneratorOf(typeof(KgAttributeA), first), GeneratorOf(typeof(KgAttributeB), first));
            Assert.Same(GeneratorOf(typeof(KgAttributeA), second), GeneratorOf(typeof(KgAttributeB), second));
            Assert.NotSame(GeneratorOf(typeof(KgAttributeA), first), GeneratorOf(typeof(KgAttributeA), second));
        }

        [Fact]
        public void A_formatter_that_is_not_a_command_builder_makes_a_generator_named_on_the_attribute_with_its_parameterless_constructor()
        {
            var generator = TableDescriptorFactory.Create(typeof(KgAttributeA), new PlainFormatter()).Keys.Single().KeyGenerator;

            Assert.IsType<KgCountingGenerator>(generator);
        }

        #endregion

        #region Entities and generators

        private sealed class PlainFormatter : IDatabaseFormatter
        {
            public string FormatTableName(string table, string? schema = null) => table;
            public string FormatColumnName(string name) => name;
            public string GetColumnDataType(ColumnDescriptor column) => throw new NotSupportedException();
            public string GetColumnKeyType(ColumnDescriptor column) => throw new NotSupportedException();
            public string FormatParameterName(string name) => "@" + name;
        }

        /// <summary>Counts from 1, per instance.</summary>
        public sealed class KgCountingGenerator : KeyGenerator<long>
        {
            private long last;

            public override long NewKey(ColumnDescriptor column) => Interlocked.Increment(ref last);
        }

        /// <summary>Counts from 1, per instance; named in code only.</summary>
        public sealed class KgActivatedGenerator : KeyGenerator<long>
        {
            private long last;

            public override long NewKey(ColumnDescriptor column) => Interlocked.Increment(ref last);
        }

        /// <summary>No parameterless constructor: never usable on the attribute.</summary>
        public sealed class KgNoConstructorGenerator(long start) : KeyGenerator<long>
        {
            public override long NewKey(ColumnDescriptor column) => start;
        }

        [Table("KgAttributeA")]
        public sealed class KgAttributeA
        {
            [Column(KeyGenerator = typeof(KgCountingGenerator))]
            public long Id { get; set; }

            [Column(Length = 20)]
            public string Label { get; set; } = "a";
        }

        [Table("KgAttributeB")]
        public sealed class KgAttributeB
        {
            [Column(KeyGenerator = typeof(KgCountingGenerator))]
            public long Id { get; set; }

            [Column(Length = 20)]
            public string Label { get; set; } = "b";
        }

        [Table("KgNoConstructor")]
        public sealed class KgNoConstructorRow
        {
            [Column(KeyGenerator = typeof(KgNoConstructorGenerator))]
            public long Id { get; set; }
        }

        [Table("KgConfiguredA")]
        public sealed class KgConfiguredA
        {
            public long Id { get; set; }

            [Column(Length = 20)]
            public string Label { get; set; } = "a";
        }

        [Table("KgConfiguredB")]
        public sealed class KgConfiguredB
        {
            public long Id { get; set; }

            [Column(Length = 20)]
            public string Label { get; set; } = "b";
        }

        #endregion
    }
}
