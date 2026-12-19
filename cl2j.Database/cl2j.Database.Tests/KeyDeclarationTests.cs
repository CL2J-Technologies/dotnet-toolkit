using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Descriptors;
using cl2j.Database.Keys;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     How SQL Server declares server-generated keys. A <c>long</c> key was refused, although
    ///     INSERT already read its identity back; a <c>Guid</c> key repeated its type
    ///     (<c>uniqueidentifier UNIQUEIDENTIFIER DEFAULT NEWID()</c>).
    /// </summary>
    public class KeyDeclarationTests
    {
        private static ICommandBuilder Builder()
        {
            return TestProviders.SqlServerBuilder();
        }

        private static ColumnDescriptor Column(Type type, string name)
            => TableDescriptorFactory.Create(type, Builder().DatabaseFormatter).Columns.Single(c => c.Name == name);

        [Fact]
        public void A_long_key_is_an_identity()
        {
            Assert.Equal(" IDENTITY(1,1) PRIMARY KEY", Builder().DatabaseFormatter.GetColumnKeyType(Column(typeof(LongKeyed), "Id")));
        }

        [Fact]
        public void A_guid_key_gets_a_default_without_repeating_its_type()
        {
            Assert.Equal(" DEFAULT NEWID() PRIMARY KEY", Builder().DatabaseFormatter.GetColumnKeyType(Column(typeof(GuidKeyed), "Id")));
        }

        [Fact]
        public void The_create_table_of_a_guid_key_names_the_type_once()
        {
            var text = Builder().CreateTableStatement(typeof(GuidKeyed)).Text;

            Assert.Contains("[Id] uniqueidentifier DEFAULT NEWID() PRIMARY KEY", text, StringComparison.Ordinal);
            Assert.DoesNotContain("UNIQUEIDENTIFIER", text, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData(typeof(LongKeyed), true)]
        [InlineData(typeof(GuidKeyed), true)]
        [InlineData(typeof(StringKeyed), false)]
        public void Only_keys_the_server_generates_are_supplied_by_the_server(Type type, bool expected)
        {
            //BulkInsert and INSERT both rely on this to decide which columns to send.
            Assert.Equal(expected, Column(type, "Id").KeySource == KeySource.Server);
        }

        [Fact]
        public void A_composite_key_is_one_table_level_constraint()
        {
            //A PRIMARY KEY on each column made the server refuse the table ("multiple primary
            //keys"). Every key column is plain NOT NULL and one constraint joins them.
            var text = Builder().CreateTableStatement(typeof(OrderLine)).Text.Replace("\r\n", "\n", StringComparison.Ordinal);

            var expected =
                "CREATE TABLE [OrderLine] \n" +
                "(\n" +
                "\t[OrderId] int NOT NULL\n" +
                "\t,[LineNo] int NOT NULL\n" +
                "\t,[Sku] varchar(20)\n" +
                "\t,CONSTRAINT [PK_OrderLine] PRIMARY KEY ([OrderId], [LineNo])\n" +
                ")\n";

            Assert.Equal(expected, text);
        }

        [Fact]
        public void A_composite_key_of_strings_is_one_table_level_constraint()
        {
            var text = Builder().CreateTableStatement(typeof(TenantScopedRow)).Text.Replace("\r\n", "\n", StringComparison.Ordinal);

            Assert.Contains("[TenantId] varchar(50) NOT NULL", text, StringComparison.Ordinal);
            Assert.Contains("CONSTRAINT [PK_TenantScopedRow] PRIMARY KEY ([TenantId], [Id])", text, StringComparison.Ordinal);
            Assert.Equal(1, text.Split("PRIMARY KEY", StringSplitOptions.None).Length - 1);
        }

        [Fact]
        public void A_composite_guid_key_has_no_default()
        {
            var text = Builder().CreateTableStatement(typeof(GuidPairKeyed)).Text;

            Assert.DoesNotContain("NEWID", text, StringComparison.Ordinal);
            Assert.Contains("PRIMARY KEY ([GroupId], [Code])", text, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData(typeof(OrderLine), "OrderId")]
        [InlineData(typeof(OrderLine), "LineNo")]
        [InlineData(typeof(GuidPairKeyed), "GroupId")]
        public void No_column_of_a_composite_key_is_supplied_by_the_server(Type type, string name)
        {
            //INSERT and BulkInsert send every column this says the server does not supply.
            var column = Column(type, name);

            Assert.False(column.KeySource == KeySource.Server);
            Assert.False(((RelationalCommandBuilder)Builder()).HasIdentityReadBack(column));
        }

        [Fact]
        public void Insert_sends_every_column_of_a_composite_key_and_asks_for_no_identity()
        {
            var statement = Builder().InsertStatement(typeof(OrderLine));

            Assert.Equal("INSERT INTO [OrderLine] ([OrderId],[LineNo],[Sku]) VALUES (@OrderId,@LineNo,@Sku)", statement.Text);
        }

        [Fact]
        public void Update_and_delete_filter_on_every_column_of_a_composite_key()
        {
            var builder = Builder();

            Assert.Equal("UPDATE [OrderLine] SET [Sku]=@Sku WHERE [OrderId]=@OrderId AND [LineNo]=@LineNo", builder.UpdateStatement(typeof(OrderLine)).Text);
            Assert.Equal("DELETE FROM [OrderLine] WHERE [OrderId]=@OrderId AND [LineNo]=@LineNo", builder.DeleteStatement(typeof(OrderLine)).Text);
        }

        [Fact]
        public void A_single_int_key_is_still_an_identity()
        {
            Assert.True(((RelationalCommandBuilder)Builder()).HasIdentityReadBack(Column(typeof(LongKeyed), "Id")));
            Assert.True(Column(typeof(LongKeyed), "Id").KeySource == KeySource.Server);
        }

        [Theory]
        [InlineData(typeof(UnboundedStringKey), "Code")]
        [InlineData(typeof(UnboundedCompositeKey), "Code")]
        public void A_string_key_without_a_length_is_refused_and_named(Type type, string property)
        {
            //varchar(max) cannot be a key, and the server's own message names neither the table
            //nor the property.
            var ex = Assert.Throws<Exceptions.DatabaseException>(() => Builder().CreateTableStatement(type));

            Assert.Contains(property, ex.Message, StringComparison.Ordinal);
            Assert.Contains("A string key needs a Length: [Column(Length = 50)]", ex.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void A_string_key_with_an_explicit_type_name_is_the_callers_choice()
        {
            var text = Builder().CreateTableStatement(typeof(StringKeyWithTypeName)).Text;

            Assert.Contains("[Slug] nvarchar(100)", text, StringComparison.Ordinal);
        }

        [Fact]
        public void A_string_column_that_is_not_a_key_may_have_no_length()
        {
            var text = Builder().CreateTableStatement(typeof(UnboundedNonKey)).Text;

            Assert.Contains("[Notes] varchar(max)", text, StringComparison.Ordinal);
        }

        [Table("UnboundedStringKey")]
        public sealed class UnboundedStringKey
        {
            [Column(Name = "Code", IsKey = true)]
            public string Code { get; set; } = string.Empty;
        }

        [Table("UnboundedCompositeKey")]
        public sealed class UnboundedCompositeKey
        {
            [Column(Name = "Tenant", IsKey = true, Length = 20)]
            public string Tenant { get; set; } = string.Empty;

            [Column(Name = "Code", IsKey = true)]
            public string Code { get; set; } = string.Empty;
        }

        [Table("StringKeyWithTypeName")]
        public sealed class StringKeyWithTypeName
        {
            [Column(Name = "Slug", IsKey = true, TypeName = "nvarchar(100)")]
            public string Slug { get; set; } = string.Empty;
        }

        [Table("UnboundedNonKey")]
        public sealed class UnboundedNonKey
        {
            [Column(Name = "Id", IsKey = true)]
            public int Id { get; set; }

            [Column(Name = "Notes")]
            public string? Notes { get; set; }
        }

        [Table("OrderLine")]
        public sealed class OrderLine
        {
            [Column(Name = "OrderId", IsKey = true)]
            public int OrderId { get; set; }

            [Column(Name = "LineNo", IsKey = true)]
            public int LineNo { get; set; }

            [Column(Name = "Sku", Length = 20)]
            public string? Sku { get; set; }
        }

        [Table("GuidPairKeyed")]
        public sealed class GuidPairKeyed
        {
            [Column(Name = "GroupId", IsKey = true)]
            public Guid GroupId { get; set; }

            [Column(Name = "Code", IsKey = true, Length = 20)]
            public string Code { get; set; } = string.Empty;
        }

        [Table("LongKeyed")]
        public sealed class LongKeyed
        {
            [Column(Name = "Id", IsKey = true)]
            public long Id { get; set; }
        }

        [Table("GuidKeyed")]
        public sealed class GuidKeyed
        {
            [Column(Name = "Id", IsKey = true)]
            public Guid Id { get; set; }
        }

        [Table("StringKeyed")]
        public sealed class StringKeyed
        {
            [Column(Name = "Id", IsKey = true, Length = 20)]
            public string Id { get; set; } = string.Empty;
        }
    }
}
