using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Keys;
using Microsoft.Data.SqlClient;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     A key marked <c>Required</c> is <c>NOT NULL</c> once. A single key the server does not
    ///     supply is already declared <c>NOT NULL</c> by <c>GetColumnKeyType</c>, and the column's
    ///     <c>Required</c> used to add a second one, which the server refuses.
    /// </summary>
    public class RequiredKeyDdlTests
    {
        private static ICommandBuilder SqlServerBuilder()
        {
            TestProviders.RegisterSqlServer();
            return CommandBuilderFactory.GetCommandBuilder(new SqlConnection());
        }

        private static string CreateTable(Type type)
            => SqlServerBuilder().GetCreateTableStatement(type).Text.Replace("\r\n", "\n", StringComparison.Ordinal);

        [Theory]
        [InlineData(typeof(RkCallerGuidRow), "[Id] uniqueidentifier NOT NULL", "[PK_RkCallerGuid] PRIMARY KEY ([Id])")]
        [InlineData(typeof(RkSelfGuidRow), "[Id] uniqueidentifier NOT NULL", "[PK_RkSelfGuid] PRIMARY KEY ([Id])")]
        [InlineData(typeof(RkCallerIntRow), "[Id] int NOT NULL", "[PK_RkCallerInt] PRIMARY KEY ([Id])")]
        [InlineData(typeof(RkSelfIntRow), "[Id] int NOT NULL", "[PK_RkSelfInt] PRIMARY KEY ([Id])")]
        [InlineData(typeof(RkStringKeyRow), "[Code] varchar(20) NOT NULL", "[PK_RkStringKey] PRIMARY KEY ([Code])")]
        public void A_required_key_the_server_does_not_supply_is_NOT_NULL_once(Type type, string column, string constraint)
        {
            var text = CreateTable(type);

            Assert.Contains($"\t{column}\n", text, StringComparison.Ordinal);
            Assert.Contains(constraint, text, StringComparison.Ordinal);
            Assert.DoesNotContain("NOT NULL NOT NULL", text, StringComparison.Ordinal);
        }

        [Fact]
        public void A_required_key_the_server_supplies_keeps_its_declaration_then_NOT_NULL()
        {
            //As in 6.7: the identity or the default, then NOT NULL from Required.
            Assert.Contains("\t[Id] int IDENTITY(1,1) PRIMARY KEY NOT NULL\n", CreateTable(typeof(RkServerIntRow)), StringComparison.Ordinal);
            Assert.Contains("\t[Id] uniqueidentifier DEFAULT NEWID() PRIMARY KEY NOT NULL\n", CreateTable(typeof(RkServerGuidRow)), StringComparison.Ordinal);
        }

        [Fact]
        public void Every_required_part_of_a_composite_key_is_NOT_NULL_once()
        {
            var text = CreateTable(typeof(RkCompositeRow));

            Assert.Contains("\t[Batch] int NOT NULL\n", text, StringComparison.Ordinal);
            Assert.Contains("\t,[Code] varchar(20) NOT NULL\n", text, StringComparison.Ordinal);
            Assert.DoesNotContain("NOT NULL NOT NULL", text, StringComparison.Ordinal);
        }

        [Table("RkCallerGuid")]
        private sealed class RkCallerGuidRow
        {
            [Column(KeySource = KeySource.Caller, Required = true)]
            public Guid Id { get; set; }
        }

        [Table("RkSelfGuid")]
        private sealed class RkSelfGuidRow
        {
            [Column(Key = KeyType.SelfGeneratedKey, Required = true)]
            public Guid Id { get; set; }
        }

        [Table("RkCallerInt")]
        private sealed class RkCallerIntRow
        {
            [Column(KeySource = KeySource.Caller, Required = true)]
            public int Id { get; set; }
        }

        [Table("RkSelfInt")]
        private sealed class RkSelfIntRow
        {
            [Column(Key = KeyType.SelfGeneratedKey, Required = true)]
            public int Id { get; set; }
        }

        [Table("RkStringKey")]
        private sealed class RkStringKeyRow
        {
            [Column(Key = KeyType.Key, Required = true, Length = 20)]
            public string Code { get; set; } = "";
        }

        [Table("RkServerInt")]
        private sealed class RkServerIntRow
        {
            [Column(Key = KeyType.Key, Required = true)]
            public int Id { get; set; }
        }

        [Table("RkServerGuid")]
        private sealed class RkServerGuidRow
        {
            [Column(Key = KeyType.Key, Required = true)]
            public Guid Id { get; set; }
        }

        [Table("RkComposite")]
        private sealed class RkCompositeRow
        {
            [Column(Key = KeyType.Key, Required = true)]
            public int Batch { get; set; }

            [Column(Key = KeyType.Key, Required = true, Length = 20)]
            public string Code { get; set; } = "";
        }
    }
}
