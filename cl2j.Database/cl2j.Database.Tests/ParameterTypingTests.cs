using System.Data;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Descriptors;
using cl2j.Database.Helpers;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     A .NET string binds as <c>nvarchar</c>. Compared against a <c>varchar</c> column, SQL
    ///     Server's data-type precedence converts the column rather than the parameter, and a
    ///     converted column cannot be seeked — the index is still there, the query stops using it.
    ///     Nothing fails and the answer stays correct, so the only symptom is an application that
    ///     gets slower as its tables grow. See issue #7.
    ///
    ///     <para>
    ///     The rule has to stay narrow. Binding every string as ANSI would silently drop every
    ///     non-ASCII character on write — an accent, an emoji, a name in Cyrillic, gone, with no
    ///     error. That is data loss, which is strictly worse than a slow query. So: keys, where the
    ///     value is an identifier rather than free text, and filters on columns declared non-Unicode, where
    ///     nothing is stored. A value written to such a column stays nvarchar. See issue #241.
    ///     </para>
    /// </summary>
    public class ParameterTypingTests
    {
        private static TableDescriptor Describe(Type type)
        {
            var formatter = TestProviders.SqlServerBuilder().DatabaseFormatter;
            return TableDescriptorFactory.Create(type, formatter);
        }

        private static ColumnDescriptor Column(Type type, string name)
            => Describe(type).Columns.Single(c => c.Name == name);

        [Fact]
        public void A_string_key_binds_as_ansi()
        {
            var dbType = ParameterTyping.DbTypeFor(Column(typeof(Customer), "Id"), "cust-1");

            Assert.Equal(DbType.AnsiString, dbType);
        }

        [Fact]
        public void A_string_column_that_is_not_a_key_is_left_alone()
        {
            //The guard against data loss. Name is free text and genuinely nvarchar; forcing ANSI
            //here would drop the accent on write and never say so.
            var dbType = ParameterTyping.DbTypeFor(Column(typeof(Customer), "Name"), "Renée");

            Assert.Null(dbType);
        }

        [Fact]
        public void A_key_that_is_not_a_string_is_left_alone()
        {
            var dbType = ParameterTyping.DbTypeFor(Column(typeof(Counter), "Id"), 42);

            Assert.Null(dbType);
        }

        [Fact]
        public void A_key_the_schema_declares_as_unicode_is_left_alone()
        {
            //The same binding runs on INSERT and UPDATE, not only on reads. A key column that is
            //genuinely nvarchar would lose its non-ASCII characters on write, silently. TypeName is
            //where the schema says so, and it is already carried into the descriptor.
            var dbType = ParameterTyping.DbTypeFor(Column(typeof(UnicodeKeyedRow), "Slug"), "café");

            Assert.Null(dbType);
        }

        [Theory]
        [InlineData(nameof(DeclaredRow.Varchar))]
        [InlineData(nameof(DeclaredRow.VarcharMax))]
        [InlineData(nameof(DeclaredRow.UpperCase))]
        [InlineData(nameof(DeclaredRow.Spaced))]
        [InlineData(nameof(DeclaredRow.Unsized))]
        [InlineData(nameof(DeclaredRow.Char))]
        [InlineData(nameof(DeclaredRow.Text))]
        public void A_filter_on_a_column_declared_non_unicode_binds_as_ansi_without_its_being_a_key(string column)
        {
            var dbType = ParameterTyping.DbTypeFor(Column(typeof(DeclaredRow), column), "link-1", filter: true);

            Assert.Equal(DbType.AnsiString, dbType);
        }

        [Theory]
        [InlineData(nameof(DeclaredRow.Varchar))]
        [InlineData(nameof(DeclaredRow.Char))]
        [InlineData(nameof(DeclaredRow.Text))]
        public void A_value_written_to_a_column_declared_non_unicode_that_is_no_key_is_left_alone(string column)
        {
            //The column may have a collation the declaration does not name: an nvarchar value is
            //converted to it by the server, a varchar one has already lost what the database's code
            //page does not hold.
            var dbType = ParameterTyping.DbTypeFor(Column(typeof(DeclaredRow), column), "Привет");

            Assert.Null(dbType);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void A_key_declared_varchar_binds_as_ansi_as_a_filter_and_as_a_value(bool filter)
        {
            var dbType = ParameterTyping.DbTypeFor(Column(typeof(DeclaredKeyRow), "Id"), "cust-1", filter);

            Assert.Equal(DbType.AnsiString, dbType);
        }

        [Table("DeclaredKeyRows")]
        private sealed class DeclaredKeyRow
        {
            [Column(IsKey = true, TypeName = "varchar(36)")]
            public string Id { get; set; } = string.Empty;
        }

        [Theory]
        [InlineData(nameof(DeclaredRow.NVarchar))]
        [InlineData(nameof(DeclaredRow.NChar))]
        [InlineData(nameof(DeclaredRow.NText))]
        [InlineData(nameof(DeclaredRow.Citext))]
        [InlineData(nameof(DeclaredRow.Longer))]
        [InlineData(nameof(DeclaredRow.Undeclared))]
        public void A_column_declared_otherwise_or_not_at_all_is_left_alone(string column)
        {
            var dbType = ParameterTyping.DbTypeFor(Column(typeof(DeclaredRow), column), "café", filter: true);

            Assert.Null(dbType);
        }

        [Fact]
        public void A_column_with_a_collation_of_its_own_is_left_alone()
        {
            //A varchar parameter is encoded in the code page of the database, not of the column: a
            //column collated otherwise would lose characters that it can hold.
            var dbType = ParameterTyping.DbTypeFor(Column(typeof(DeclaredRow), nameof(DeclaredRow.Collated)), "Привет", filter: true);

            Assert.Null(dbType);
        }

        [Fact]
        public void A_date_is_not_concerned_by_a_non_unicode_declaration()
        {
            var dbType = ParameterTyping.DbTypeFor(Column(typeof(DeclaredRow), nameof(DeclaredRow.Varchar)), new DateTime(2026, 1, 1), filter: true);

            Assert.Null(dbType);
        }

        [Table("DeclaredRows")]
        private sealed class DeclaredRow
        {
            [Column(TypeName = "varchar(36)")]
            public string? Varchar { get; set; }

            [Column(TypeName = "varchar(max)")]
            public string? VarcharMax { get; set; }

            [Column(TypeName = "VarChar(36)")]
            public string? UpperCase { get; set; }

            [Column(TypeName = " varchar (36)")]
            public string? Spaced { get; set; }

            [Column(TypeName = "varchar")]
            public string? Unsized { get; set; }

            [Column(TypeName = "char(2)")]
            public string? Char { get; set; }

            [Column(TypeName = "text")]
            public string? Text { get; set; }

            [Column(TypeName = "nvarchar(36)")]
            public string? NVarchar { get; set; }

            [Column(TypeName = "nchar(2)")]
            public string? NChar { get; set; }

            [Column(TypeName = "ntext")]
            public string? NText { get; set; }

            [Column(TypeName = "citext")]
            public string? Citext { get; set; }

            [Column(TypeName = "charset_name")]
            public string? Longer { get; set; }

            [Column(Length = 36)]
            public string? Undeclared { get; set; }

            [Column(TypeName = "varchar(40) COLLATE Cyrillic_General_CI_AS")]
            public string? Collated { get; set; }
        }

        [Fact]
        public void Without_a_column_there_is_no_opinion()
        {
            //Nothing says the value is an identifier, so inference stays as ADO.NET left it.
            var dbType = ParameterTyping.DbTypeFor(null, "cust-1");

            Assert.Null(dbType);
        }
    }
}
