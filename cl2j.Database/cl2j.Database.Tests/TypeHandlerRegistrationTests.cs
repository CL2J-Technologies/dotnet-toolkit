using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;
using cl2j.Database.Domain;
using cl2j.Database.Exceptions;
using cl2j.Database.Helpers;
using cl2j.Database.MySql;
using cl2j.Database.PostgreSql;
using cl2j.Database.SqlServer;
using cl2j.Database.TypeHandlers;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     How a type handler reaches the command builder of the database it was registered on, and
    ///     which registrations are refused.
    /// </summary>
    public class TypeHandlerRegistrationTests
    {
        private const string ConnectionString = "Server=localhost;Database=Test";

        private static IDatabaseBuilder AddDatabase(IServiceCollection services, string? name = null)
            => name is null
                ? services.AddSqlServerDatabase(o => o.ConnectionString = ConnectionString)
                : services.AddSqlServerDatabase(name, o => o.ConnectionString = ConnectionString);

        private static TypeHandlerCollection? Handlers(ICommandBuilder commandBuilder) => commandBuilder.DatabaseFormatter.TypeHandlers;

        [Fact]
        public void The_class_and_the_lambda_form_both_reach_the_command_builder()
        {
            var handler = new EmailHandler();
            var services = new ServiceCollection();
            AddDatabase(services)
                .AddTypeHandler(handler)
                .AddTypeHandler<OrderId, int>(id => id.Value, value => new OrderId(value));

            using var provider = services.BuildServiceProvider();
            var handlers = Handlers(provider.GetRequiredService<ICommandBuilder>());

            Assert.NotNull(handlers);
            Assert.Same(handler, handlers.Find(typeof(Email)));
            var lambda = Assert.IsAssignableFrom<TypeHandler<OrderId, int>>(handlers.Find(typeof(OrderId)));
            Assert.Equal(typeof(OrderId), lambda.ClrType);
            Assert.Equal(typeof(int), lambda.StoredType);
            Assert.Equal(7, lambda.ToStored(new OrderId(7)));
            Assert.Equal(new OrderId(8), lambda.FromStored(8));
        }

        [Fact]
        public void A_nullable_value_type_finds_the_handler_of_the_type_it_wraps()
        {
            var services = new ServiceCollection();
            AddDatabase(services).AddTypeHandler(new OrderIdHandler());

            using var provider = services.BuildServiceProvider();
            var handlers = Handlers(provider.GetRequiredService<ICommandBuilder>())!;

            Assert.Same(handlers.Find(typeof(OrderId)), handlers.Find(typeof(OrderId?)));
            Assert.Null(handlers.Find(typeof(Email)));
            Assert.Null(handlers.Find(typeof(int)));
        }

        [Fact]
        public void Each_database_sees_only_its_own_handlers()
        {
            var services = new ServiceCollection();
            AddDatabase(services).AddTypeHandler(new EmailHandler());
            AddDatabase(services, "other").AddTypeHandler(new OrderIdHandler());
            AddDatabase(services, "plain");

            using var provider = services.BuildServiceProvider();
            var first = Handlers(provider.GetRequiredService<ICommandBuilder>())!;
            var second = Handlers(provider.GetRequiredKeyedService<ICommandBuilder>("other"))!;

            Assert.NotNull(first.Find(typeof(Email)));
            Assert.Null(first.Find(typeof(OrderId)));
            Assert.NotNull(second.Find(typeof(OrderId)));
            Assert.Null(second.Find(typeof(Email)));
            Assert.Null(Handlers(provider.GetRequiredKeyedService<ICommandBuilder>("plain")));
        }

        [Fact]
        public void A_formatter_that_says_nothing_has_no_handlers()
        {
            IDatabaseFormatter formatter = new SilentFormatter();

            Assert.Null(formatter.TypeHandlers);
        }

        [Fact]
        public void A_built_in_type_can_be_given_a_handler()
        {
            var services = new ServiceCollection();
            AddDatabase(services)
                .AddTypeHandler<string, string>(s => s, s => s)
                .AddTypeHandler<bool, string>(b => b ? "Y" : "N", s => s == "Y");

            using var provider = services.BuildServiceProvider();
            var handlers = Handlers(provider.GetRequiredService<ICommandBuilder>())!;

            Assert.Equal(typeof(string), handlers.Find(typeof(string))!.StoredType);
            Assert.Equal(typeof(string), handlers.Find(typeof(bool?))!.StoredType);
        }

        [Fact]
        public void A_nullable_type_cannot_be_registered_on_either_side()
        {
            var builder = AddDatabase(new ServiceCollection());

            var handled = Assert.Throws<ArgumentException>(() => builder.AddTypeHandler<OrderId?, int>(_ => 0, _ => null));
            var stored = Assert.Throws<ArgumentException>(() => builder.AddTypeHandler<OrderId, int?>(_ => 0, _ => default));

            Assert.Contains("Nullable", handled.Message, StringComparison.Ordinal);
            Assert.Contains("Nullable", stored.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void Any_type_can_be_a_stored_type()
        {
            var services = new ServiceCollection();
            AddDatabase(services)
                .AddTypeHandler<OrderId, uint>(_ => 0, _ => default)
                .AddTypeHandler<Money, string[]>(_ => [], _ => default);

            using var provider = services.BuildServiceProvider();
            var handlers = Handlers(provider.GetRequiredService<ICommandBuilder>())!;

            Assert.Equal(typeof(uint), handlers.Find(typeof(OrderId))!.StoredType);
            Assert.Equal(typeof(string[]), handlers.Find(typeof(Money))!.StoredType);
        }

        [Fact]
        public void Enums_and_unsigned_integers_can_be_handled_and_an_enum_can_be_stored()
        {
            var services = new ServiceCollection();
            AddDatabase(services)
                .AddTypeHandler(new PriorityAsTextHandler())
                .AddTypeHandler<uint, long>(value => value, value => (uint)value)
                .AddTypeHandler<BigOrderId, Priority>(_ => Priority.Low, _ => default);

            using var provider = services.BuildServiceProvider();
            var handlers = Handlers(provider.GetRequiredService<ICommandBuilder>())!;

            Assert.Equal(typeof(string), handlers.Find(typeof(Priority))!.StoredType);
            Assert.Equal(typeof(long), handlers.Find(typeof(uint))!.StoredType);
            Assert.Equal(typeof(Priority), handlers.Find(typeof(BigOrderId))!.StoredType);
        }

        [Fact]
        public void A_second_handler_for_a_type_on_the_same_database_is_refused()
        {
            var services = new ServiceCollection();
            var builder = AddDatabase(services).AddTypeHandler(new EmailHandler());

            var exception = Assert.Throws<InvalidOperationException>(() => builder.AddTypeHandler<Email, string>(e => e.Address, a => new Email(a)));

            Assert.Contains(nameof(Email), exception.Message, StringComparison.Ordinal);
            AddDatabase(services, "other").AddTypeHandler(new EmailHandler());
        }

        [Fact]
        public void A_second_handler_for_a_type_on_a_named_database_names_the_database()
        {
            var builder = AddDatabase(new ServiceCollection(), "reporting").AddTypeHandler(new EmailHandler());

            var exception = Assert.Throws<InvalidOperationException>(() => builder.AddTypeHandler(new EmailHandler()));

            Assert.Contains("reporting", exception.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void The_arguments_are_required()
        {
            var builder = AddDatabase(new ServiceCollection());

            Assert.Throws<ArgumentNullException>(() => builder.AddTypeHandler(null!));
            Assert.Throws<ArgumentNullException>(() => builder.AddTypeHandler<Email, string>(null!, a => new Email(a)));
            Assert.Throws<ArgumentNullException>(() => builder.AddTypeHandler<Email, string>(e => e.Address, null!));
            Assert.Throws<ArgumentNullException>(() => TypeHandlerExtensionsCall(null!));
        }

        private static IDatabaseBuilder TypeHandlerExtensionsCall(IDatabaseBuilder builder) => builder.AddTypeHandler(new EmailHandler());

        //The list of built-in types, which decides how a handled column is read, against what each
        //provider maps.
        public static TheoryData<Type> CandidateTypes =>
        [
            typeof(bool), typeof(byte), typeof(sbyte), typeof(short), typeof(ushort), typeof(int), typeof(uint),
            typeof(long), typeof(ulong), typeof(float), typeof(double), typeof(decimal), typeof(Guid),
            typeof(string), typeof(byte[]), typeof(DateTime), typeof(DateTimeOffset), typeof(DateOnly),
            typeof(TimeOnly), typeof(TimeSpan), typeof(char), typeof(Uri), typeof(string[]), typeof(Half),
        ];

        [Theory]
        [MemberData(nameof(CandidateTypes))]
        public void The_built_in_types_are_the_ones_every_provider_maps(Type type)
        {
            var services = new ServiceCollection();
            services.AddSqlServerDatabase("sqlserver", o => o.ConnectionString = ConnectionString);
            services.AddMySqlDatabase("mysql", o => o.ConnectionString = ConnectionString);
            services.AddPostgreSqlDatabase("postgresql", o => o.ConnectionString = ConnectionString);
            using var provider = services.BuildServiceProvider();

            foreach (var name in new[] { "sqlserver", "mysql", "postgresql" })
            {
                var formatter = provider.GetRequiredKeyedService<ICommandBuilder>(name).DatabaseFormatter;
                var column = TableDescriptorFactory.Create(typeof(Holder<>).MakeGenericType(type), formatter).Columns.Single();

                var mapped = Record.Exception(() => formatter.GetColumnDataType(column)) is null;

                Assert.True(mapped == BuiltInTypes.Contains(type), $"{name} {(mapped ? "maps" : "does not map")} {type}");
            }
        }

        private sealed class Holder<T>
        {
            //The precision a decimal column needs; the other types ignore it.
            [Column(Length = 10, Decimals = 2)]
            public T? V { get; set; }
        }

        private sealed class SilentFormatter : IDatabaseFormatter
        {
            public string FormatTableName(string table, string? schema = null) => table;

            public string FormatColumnName(string name) => name;

            public string GetColumnDataType(ColumnDescriptor column) => throw new NotSupportedException();

            public string GetColumnKeyType(ColumnDescriptor column) => throw new NotSupportedException();

            public string FormatParameterName(string name) => name;
        }
    }
}
