using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Descriptors;
using Microsoft.Data.SqlClient;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     The column descriptor carries the settings of its column, resolved once when the type is
    ///     described. Every statement and reader asks the descriptor, not the attribute, so that a
    ///     column can later be described by something other than an attribute.
    /// </summary>
    public class ColumnModelTests
    {
        private static IDatabaseFormatter Formatter()
        {
            TestProviders.RegisterSqlServer();
            return CommandBuilderFactory.GetCommandBuilder(new SqlConnection()).DatabaseFormatter;
        }

        private static ColumnDescriptor Column(Type type, string name)
            => TableDescriptorFactory.Create(type, Formatter()).Columns.Single(c => c.Name == name);

        [Fact]
        public void A_column_carries_the_settings_its_attribute_declares()
        {
            var column = Column(typeof(ModelledOrder), "Label");

            Assert.Equal("nvarchar(80)", column.TypeName);
            Assert.Equal(80, column.Length);
            Assert.True(column.Required);
            Assert.Equal("'none'", column.Default);
            Assert.False(column.Json);
        }

        [Fact]
        public void A_decimal_column_carries_its_precision_and_scale()
        {
            var column = Column(typeof(ModelledOrder), "Amount");

            Assert.Equal(18, column.Length);
            Assert.Equal(4, column.Decimals);
        }

        [Fact]
        public void A_json_column_says_so()
        {
            Assert.True(Column(typeof(ModelledOrder), "Lines").Json);
        }

        [Fact]
        public void A_column_without_an_attribute_carries_the_defaults()
        {
            var column = Column(typeof(ModelledOrder), "Note");

            Assert.Null(column.TypeName);
            Assert.Equal(0, column.Length);
            Assert.Equal(0, column.Decimals);
            Assert.False(column.Required);
            Assert.False(column.Json);
            Assert.Null(column.Default);
            Assert.Null(column.ForeignKey);
            Assert.False(column.IsKey);
        }

        [Fact]
        public void A_type_name_and_a_default_the_attribute_leaves_out_are_not_set()
        {
            //null is "not set": an attribute that declares other settings leaves these empty.
            var column = Column(typeof(ModelledOrder), "Amount");

            Assert.Null(column.TypeName);
            Assert.Null(column.Default);
        }

        [Fact]
        public void The_text_of_a_column_without_a_type_name_or_a_default_is_unchanged()
        {
            Assert.Equal("Note Column[Name=, TypeName=, Key=None, Required=False, Json=False, Length=0, Decimals=0, Default=]", Column(typeof(ModelledOrder), "Note").ToString());
        }

        [Theory]
        [InlineData(typeof(AutoKeyedRow))]
        [InlineData(typeof(SelfKeyedRow))]
        public void A_generated_key_is_a_key(Type type)
        {
            Assert.True(Column(type, "Code").IsKey);
            Assert.False(Column(type, "Label").IsKey);
        }

        [Fact]
        public void The_decimal_type_of_create_table_follows_the_settings_the_column_carries()
        {
            //The attribute says decimal(18,2). The descriptor is what the column is: a setting given
            //anywhere else than the attribute must reach the provider's type.
            var column = Column(typeof(ResizedDecimalRow), "Amount");
            column.Length = 10;
            column.Decimals = 3;

            Assert.Equal("decimal(10,3)", Formatter().GetColumnDataType(column));
        }

        [Fact]
        public void The_json_type_of_create_table_follows_the_settings_the_column_carries()
        {
            var column = Column(typeof(ResizedJsonRow), "Lines");
            column.Length = 200;

            Assert.Equal("nvarchar(200)", Formatter().GetColumnDataType(column));
        }

        [Fact]
        public void A_foreign_key_carries_its_constraint_and_what_it_references()
        {
            var column = Column(typeof(ModelledOrder), "CustomerId");

            Assert.Equal(new ColumnForeignKey("FK_ModelledOrders_Customers", "Customers", "Id", "sales"), column.ForeignKey);
        }

        [Fact]
        public void A_foreign_key_without_a_schema_references_none()
        {
            var column = Column(typeof(ModelledOrder), "WarehouseId");

            Assert.Equal(new ColumnForeignKey("FK_ModelledOrders_Warehouses", "Warehouses", "Code", null), column.ForeignKey);
        }

        [Fact]
        public void A_declared_key_is_a_key()
        {
            Assert.True(Column(typeof(ModelledOrder), "OrderNumber").IsKey);
        }

        [Fact]
        public void A_column_named_Id_is_not_a_key_when_another_column_is_declared_one()
        {
            Assert.False(Column(typeof(ModelledOrder), "Id").IsKey);
        }

        [Fact]
        public void A_column_named_Id_is_the_key_by_convention_when_none_is_declared()
        {
            Assert.True(Column(typeof(ConventionKeyedRow), "Id").IsKey);
            Assert.False(Column(typeof(ConventionKeyedRow), "Name").IsKey);
        }

        [Fact]
        public void A_key_by_convention_keeps_the_settings_its_attribute_declares()
        {
            var column = Column(typeof(ConventionKeyedSizedRow), "Id");

            Assert.True(column.IsKey);
            Assert.Equal("char(40)", column.TypeName);
            Assert.Equal(40, column.Length);
            Assert.True(column.Required);
            Assert.Equal("'x'", column.Default);
            Assert.Null(column.ForeignKey);
        }

        [Fact]
        public void The_text_of_a_column_shows_the_settings_it_carries()
        {
            var text = Column(typeof(ModelledOrder), "Label").ToString();

            Assert.Equal("Label Column[Name=Label, TypeName=nvarchar(80), Key=None, Required=True, Json=False, Length=80, Decimals=0, Default='none']", text);
        }

        [Fact]
        public void The_declared_type_is_the_type_name_the_column_carries()
        {
            Assert.Equal("nvarchar(80)", Column(typeof(ModelledOrder), "Label").DeclaredType);
        }

        [Fact]
        public void Two_foreign_keys_with_the_same_values_are_equal()
        {
            Assert.Equal(new ColumnForeignKey("FK", "T", "Id", null), new ColumnForeignKey("FK", "T", "Id", null));
            Assert.NotEqual(new ColumnForeignKey("FK", "T", "Id", null), new ColumnForeignKey("FK", "T", "Id", "dbo"));
        }
    }

    [Table("ModelledOrders")]
    public sealed class ModelledOrder
    {
        [Column(Key = KeyType.Key, Length = 20)]
        public string OrderNumber { get; set; } = string.Empty;

        //Not the key: another column is declared one, so the convention does not apply.
        public int Id { get; set; }

        [Column(Name = "Label", TypeName = "nvarchar(80)", Length = 80, Required = true, Default = "'none'")]
        public string Title { get; set; } = string.Empty;

        [Column(Length = 18, Decimals = 4)]
        public decimal Amount { get; set; }

        [Column(Json = true)]
        public List<string> Lines { get; set; } = [];

        [ForeignKey("FK_ModelledOrders_Customers", "Customers", "Id", "sales")]
        public int CustomerId { get; set; }

        [ForeignKey("FK_ModelledOrders_Warehouses", "Warehouses", "Code")]
        public string WarehouseId { get; set; } = string.Empty;

        public string? Note { get; set; }
    }

    public sealed class ConventionKeyedRow
    {
        public int Id { get; set; }

        public string Name { get; set; } = string.Empty;
    }

    public sealed class AutoKeyedRow
    {
        [Column(Key = KeyType.AutoGeneratedKey, Length = 40, KeyPrefix = "a-")]
        public string Code { get; set; } = string.Empty;

        public string Label { get; set; } = string.Empty;
    }

    public sealed class SelfKeyedRow
    {
        [Column(Key = KeyType.SelfGeneratedKey, Length = 40)]
        public string Code { get; set; } = string.Empty;

        public string Label { get; set; } = string.Empty;
    }

    //Each used by one test only, which changes the settings of its cached descriptor.
    public sealed class ResizedDecimalRow
    {
        [Column(Length = 18, Decimals = 2)]
        public decimal Amount { get; set; }
    }

    public sealed class ResizedJsonRow
    {
        [Column(Json = true, Length = 100)]
        public List<string> Lines { get; set; } = [];
    }

    public sealed class ConventionKeyedSizedRow
    {
        [Column(TypeName = "char(40)", Length = 40, Required = true, Default = "'x'")]
        public string Id { get; set; } = string.Empty;
    }
}
