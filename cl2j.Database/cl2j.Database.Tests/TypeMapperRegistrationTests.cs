using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;
using cl2j.Database.Domain;
using cl2j.Database.Exceptions;
using cl2j.Database.SqlServer;
using cl2j.Database.TypeHandlers;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     How a type mapper reaches the command builder of the database it was registered on, what it
    ///     is given, and what it takes the place of.
    /// </summary>
    public class TypeMapperRegistrationTests
    {
        private const string ConnectionString = "Server=localhost;Database=Test";

        private static IDatabaseBuilder AddDatabase(IServiceCollection services, string? name = null)
            => name is null
                ? services.AddSqlServerDatabase(o => o.ConnectionString = ConnectionString)
                : services.AddSqlServerDatabase(name, o => o.ConnectionString = ConnectionString);

        private static ColumnDescriptor Column(ICommandBuilder builder, Type type, string name)
            => TableDescriptorFactory.Create(type, builder.DatabaseFormatter).Columns.Single(c => c.Name == name);

        private static string[] Lines(ICommandBuilder builder, Type type)
            => [.. builder.GetCreateTableStatement(type).Text.Split('\n').Select(line => line.Trim().TrimStart(','))];

        private static FirstOfTypeMappers Strings(TypeMapper inner, string type)
            => new FirstOfTypeMappers(new FunctionTypeMapper(columnType: c => c.Property.PropertyType == typeof(string) ? type : null), inner);

        [Fact]
        public void A_mapper_that_ignores_the_provider_replaces_it_and_its_registered_handlers()
        {
            var builder = TypeHandlerHarness.SqlServer(b => b
                .AddTypeHandler(new EmailHandler())
                .UseTypeMapper(_ => new FunctionTypeMapper(columnType: c => c.Property.Name == "Id" ? "int" : "blob")));

            Assert.Null(Column(builder, typeof(Contact), "Email").TypeHandler);
            Assert.Contains("[Label] blob", Lines(builder, typeof(Toggle)));
            Assert.Contains("[Active] blob", Lines(builder, typeof(Toggle)));
        }

        [Fact]
        public void A_replacing_mapper_without_a_column_type_gets_no_provider_type()
        {
            var builder = TypeHandlerHarness.SqlServer(b => b
                .UseTypeMapper(_ => new FunctionTypeMapper(columnType: c => c.Property.Name == "Id" ? "int" : null)));

            var exception = Assert.Throws<DatabaseException>(() => builder.GetCreateTableStatement(typeof(Toggle)));

            Assert.Contains("No column type for 'Boolean' on 'Active'", exception.Message, StringComparison.Ordinal);
            Assert.Contains("type mapper", exception.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void Ours_first_adds_only_what_the_provider_lacks()
        {
            var builder = TypeHandlerHarness.SqlServer(b => b
                .AddTypeHandler(new OrderIdHandler())
                .UseTypeMapper(ours => new FirstOfTypeMappers(ours, new FunctionTypeMapper(columnType: _ => "xtype"))));

            var lines = Lines(builder, typeof(Mailbox));

            Assert.Contains("[Tags] xtype", lines);
            Assert.Contains("[Total] xtype", lines);
            Assert.Contains("[Id] int IDENTITY(1,1) PRIMARY KEY", lines);
            Assert.Contains("[Label] varchar(max)", Lines(builder, typeof(Toggle)));
            Assert.Null(Column(builder, typeof(Toggle), "Label").DeclaredType);
        }

        [Fact]
        public void Theirs_first_overrides_the_provider_and_falls_back_to_it()
        {
            var builder = TypeHandlerHarness.SqlServer(b => b.UseTypeMapper(ours => Strings(ours, "nvarchar(max)")));

            var lines = Lines(builder, typeof(Toggle));
            var plain = Lines(TypeHandlerHarness.SqlServer(_ => { }), typeof(Toggle));

            Assert.Contains("[Label] nvarchar(max)", lines);
            Assert.Equal(plain.Select(l => l.Replace("[Label] varchar", "[Label] nvarchar", StringComparison.Ordinal)), lines);
            Assert.Equal("nvarchar(max)", Column(builder, typeof(Toggle), "Label").DeclaredType);
            Assert.Null(Column(builder, typeof(Toggle), "Active").DeclaredType);
        }

        [Fact]
        public void The_first_mapper_is_given_the_registered_handlers_whatever_the_registration_order()
        {
            var handler = new EmailHandler();
            static TypeMapper Check(TypeMapper ours) => new ForwardingTypeMapper(ours);

            var before = TypeHandlerHarness.SqlServer(b => b.UseTypeMapper(Check).AddTypeHandler(handler));
            var after = TypeHandlerHarness.SqlServer(b => b.AddTypeHandler(handler).UseTypeMapper(Check));

            Assert.Same(handler, Column(before, typeof(Contact), "Email").TypeHandler);
            Assert.Same(handler, Column(after, typeof(Contact), "Email").TypeHandler);
        }

        [Fact]
        public void A_mapper_asked_first_wins_over_a_registered_handler()
        {
            var registered = new EmailHandler();
            var mapped = new EmailHandler();

            var builder = TypeHandlerHarness.SqlServer(b => b
                .UseTypeMapper(ours => new FirstOfTypeMappers(
                    new FunctionTypeMapper(c => c.Property.PropertyType == typeof(Email) ? mapped : null),
                    ours))
                .AddTypeHandler(registered));

            Assert.Same(mapped, Column(builder, typeof(Contact), "Email").TypeHandler);
        }

        [Fact]
        public void Mappers_compose_in_registration_order()
        {
            var builder = TypeHandlerHarness.SqlServer(b => b
                .UseTypeMapper(ours => new RewritingTypeMapper(ours, t => t + "A"))
                .UseTypeMapper(previous => new RewritingTypeMapper(previous, t => t + "B")));

            Assert.Contains("[Label] varchar(max)AB", Lines(builder, typeof(Toggle)));
        }

        [Fact]
        public void Each_database_maps_the_same_entity_its_own_way()
        {
            var services = new ServiceCollection();
            AddDatabase(services).UseTypeMapper(ours => Strings(ours, "first"));
            AddDatabase(services, "other").UseTypeMapper(ours => Strings(ours, "second"));
            AddDatabase(services, "plain");

            using var provider = services.BuildServiceProvider();

            Assert.Contains("[Label] first", Lines(provider.GetRequiredService<ICommandBuilder>(), typeof(Toggle)));
            Assert.Contains("[Label] second", Lines(provider.GetRequiredKeyedService<ICommandBuilder>("other"), typeof(Toggle)));
            Assert.Contains("[Label] varchar(max)", Lines(provider.GetRequiredKeyedService<ICommandBuilder>("plain"), typeof(Toggle)));
        }

        [Theory]
        [InlineData(null, "the default database")]
        [InlineData("reporting", "the database 'reporting'")]
        public void A_factory_that_returns_no_mapper_is_refused(string? name, string database)
        {
            var services = new ServiceCollection();
            AddDatabase(services, name).UseTypeMapper(_ => null!);
            using var provider = services.BuildServiceProvider();

            var exception = Assert.Throws<DatabaseException>(() => name is null
                ? provider.GetRequiredService<ICommandBuilder>()
                : provider.GetRequiredKeyedService<ICommandBuilder>(name));

            Assert.Contains(database, exception.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void The_arguments_are_required()
        {
            var builder = AddDatabase(new ServiceCollection());

            Assert.Throws<ArgumentNullException>(() => builder.UseTypeMapper(null!));
            Assert.Throws<ArgumentNullException>(() => Use(null!));
            Assert.Throws<ArgumentNullException>(() => new ForwardingTypeMapper(null!));
        }

        private static IDatabaseBuilder Use(IDatabaseBuilder builder) => builder.UseTypeMapper(ours => ours);

        [Theory]
        [InlineData(typeof(string))]
        [InlineData(typeof(int))]
        public void A_handler_of_another_type_than_the_property_is_refused(Type handled)
        {
            TypeHandler wrong = handled == typeof(string) ? new EmailHandler() : new OrderIdHandler();
            var builder = TypeHandlerHarness.SqlServer(b => b
                .UseTypeMapper(_ => new FunctionTypeMapper(c => c.Property.Name == "Label" ? wrong : null)));

            var exception = Assert.Throws<DatabaseException>(() => TableDescriptorFactory.Create(typeof(Toggle), builder.DatabaseFormatter));

            Assert.Contains("Toggle.Label", exception.Message, StringComparison.Ordinal);
            Assert.Contains(wrong.ClrType.Name, exception.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void A_handler_storing_a_nullable_type_is_refused()
        {
            var builder = TypeHandlerHarness.SqlServer(b => b
                .UseTypeMapper(_ => new FunctionTypeMapper(c => c.Property.PropertyType == typeof(Email) ? new NullableStoredEmailHandler() : null)));

            var exception = Assert.Throws<DatabaseException>(() => TableDescriptorFactory.Create(typeof(Mailbox), builder.DatabaseFormatter));

            Assert.Contains("Mailbox.Email", exception.Message, StringComparison.Ordinal);
            Assert.Contains("Nullable", exception.Message, StringComparison.Ordinal);
        }
    }
}
