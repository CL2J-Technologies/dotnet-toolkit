using cl2j.Database.CommandBuilders;
using cl2j.Database.Descriptors;
using cl2j.Database.Domain;
using cl2j.Database.Exceptions;
using cl2j.Database.Keys;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     A handled column is declared, keyed and identified from its stored type.
    /// </summary>
    public class TypeHandlerStatementTests
    {
        private static ColumnDescriptor Column(ICommandBuilder builder, Type type, string name)
            => TableDescriptorFactory.Create(type, builder.DatabaseFormatter).Columns.Single(c => c.Name == name);

        private static string[] Lines(ICommandBuilder builder, Type type)
            => [.. builder.CreateTableStatement(type).Text.Split('\n').Select(line => line.Trim().TrimStart(','))];

        [Theory]
        [InlineData("Id", typeof(OrderId), typeof(int))]
        [InlineData("Email", typeof(Email), typeof(string))]
        [InlineData("Total", typeof(Money), typeof(decimal))]
        [InlineData("Discount", typeof(Money?), typeof(decimal?))]
        [InlineData("Priority", typeof(Priority), typeof(string))]
        [InlineData("Previous", typeof(Priority?), typeof(string))]
        [InlineData("Parent", typeof(OrderId?), typeof(int?))]
        public void A_column_knows_its_handler_and_the_type_it_stores(string name, Type propertyType, Type storedType)
        {
            var column = Column(TypeHandlerHarness.SqlServer(), typeof(Contact), name);

            Assert.Equal(propertyType, column.Property.PropertyType);
            Assert.Equal(storedType, column.StoredType);
            Assert.Equal(Nullable.GetUnderlyingType(propertyType) ?? propertyType, column.TypeHandler!.ClrType);
        }

        [Fact]
        public void A_column_without_a_handler_stores_its_property_type()
        {
            var column = Column(TypeHandlerHarness.SqlServer(), typeof(DocumentKeyed), "Title");

            Assert.Null(column.TypeHandler);
            Assert.Equal(typeof(string), column.StoredType);
        }

        [Fact]
        public void A_table_is_declared_from_the_stored_types()
        {
            var lines = Lines(TypeHandlerHarness.SqlServer(), typeof(Contact));

            Assert.Contains("[Id] int IDENTITY(1,1) PRIMARY KEY", lines);
            Assert.Contains("[Email] varchar(100)", lines);
            Assert.Contains("[Backup] varchar(max)", lines);
            Assert.Contains("[Total] decimal(18,2)", lines);
            Assert.Contains("[Discount] decimal(18,2)", lines);
            //An enum stored as text is a text column: nothing forces it NOT NULL.
            Assert.Contains("[Priority] varchar(10)", lines);
            Assert.Contains("[Previous] varchar(10)", lines);
            Assert.Contains("[Parent] int", lines);
        }

        [Fact]
        public void A_decimal_stored_value_still_needs_its_precision()
        {
            var builder = TypeHandlerHarness.SqlServer();

            var exception = Assert.Throws<DatabaseException>(() => builder.CreateTableStatement(typeof(MoneyWithoutPrecision)));

            Assert.Contains("precision", exception.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void An_enum_stored_as_an_enum_stays_required()
        {
            var builder = TypeHandlerHarness.SqlServer(b => b.AddTypeHandler<Money, Priority>(_ => Priority.Low, _ => default));

            Assert.Contains("[Total] int NOT NULL", Lines(builder, typeof(MoneyWithoutPrecision)));
        }

        [Fact]
        public void TypeName_and_Json_win_over_the_handler()
        {
            var builder = TypeHandlerHarness.SqlServer();
            var lines = Lines(builder, typeof(DeclaredContact));

            Assert.Contains("[Typed] citext", lines);
            Assert.Contains("[Document] nvarchar(max)", lines);
            Assert.Contains("[Needed] varchar(50) NOT NULL", lines);
            Assert.Null(Column(builder, typeof(DeclaredContact), "Document").TypeHandler);
            Assert.Equal(typeof(Email), Column(builder, typeof(DeclaredContact), "Document").StoredType);
        }

        [Fact]
        public void A_key_stored_as_a_long_is_an_identity()
        {
            var builder = TypeHandlerHarness.SqlServer();
            var column = Column(builder, typeof(BigKeyed), "Id");

            Assert.True(((RelationalCommandBuilder)builder).HasIdentityReadBack(column));
            Assert.True(column.KeySource == KeySource.Server);
            Assert.Contains("[Id] bigint IDENTITY(1,1) PRIMARY KEY", Lines(builder, typeof(BigKeyed)));
            Assert.EndsWith(";SELECT CAST(SCOPE_IDENTITY() AS bigint)", builder.InsertStatement(typeof(BigKeyed)).Text, StringComparison.Ordinal);
        }

        [Fact]
        public void A_key_stored_as_an_int_is_an_identity()
        {
            var builder = TypeHandlerHarness.SqlServer();

            Assert.True(((RelationalCommandBuilder)builder).HasIdentityReadBack(Column(builder, typeof(Contact), "Id")));
            Assert.EndsWith(";SELECT CAST(SCOPE_IDENTITY() AS int)", builder.InsertStatement(typeof(Contact)).Text, StringComparison.Ordinal);
        }

        [Fact]
        public void A_key_stored_as_a_guid_gets_the_guid_default()
        {
            var builder = TypeHandlerHarness.SqlServer();
            var column = Column(builder, typeof(CustomerKeyed), "Id");

            Assert.False(((RelationalCommandBuilder)builder).HasIdentityReadBack(column));
            Assert.True(column.KeySource == KeySource.Server);
            Assert.Contains("[Id] uniqueidentifier DEFAULT NEWID() PRIMARY KEY", Lines(builder, typeof(CustomerKeyed)));
        }

        [Fact]
        public void A_key_stored_as_a_string_is_supplied_by_the_caller_and_needs_a_length()
        {
            var builder = TypeHandlerHarness.SqlServer();
            var lines = Lines(builder, typeof(DocumentKeyed));

            Assert.False(Column(builder, typeof(DocumentKeyed), "Id").KeySource == KeySource.Server);
            Assert.Contains("[Id] varchar(40) NOT NULL", lines);
            Assert.Contains("CONSTRAINT [PK_DocumentKeyed] PRIMARY KEY ([Id])", lines);

            var exception = Assert.Throws<DatabaseException>(() => builder.CreateTableStatement(typeof(UnboundedDocumentKeyed)));
            Assert.Contains("UnboundedDocumentKeyed.Id: A string key needs a Length", exception.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void A_handled_column_of_a_composite_key_is_not_generated_by_the_server()
        {
            var builder = TypeHandlerHarness.SqlServer();
            var column = Column(builder, typeof(OrderLine), "Order");

            Assert.False(((RelationalCommandBuilder)builder).HasIdentityReadBack(column));
            Assert.False(column.KeySource == KeySource.Server);
            Assert.Contains("[Order] int NOT NULL", Lines(builder, typeof(OrderLine)));
        }

        [Fact]
        public void A_type_without_a_handler_is_refused_and_the_message_names_the_way_out()
        {
            var builder = TypeHandlerHarness.SqlServer(_ => { });

            var exception = Assert.Throws<DatabaseException>(() => builder.CreateTableStatement(typeof(DocumentKeyedElsewhere)));

            Assert.Contains("No column type for 'Email' on 'Contact'", exception.Message, StringComparison.Ordinal);
            Assert.Contains("[Column(TypeName", exception.Message, StringComparison.Ordinal);
            Assert.Contains("AddTypeHandler", exception.Message, StringComparison.Ordinal);
        }

        private sealed class DocumentKeyedElsewhere
        {
            public Email? Contact { get; set; }
        }
    }
}
