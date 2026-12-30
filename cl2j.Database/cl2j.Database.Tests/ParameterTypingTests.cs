using System.Data;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Descriptors;
using cl2j.Database.Helpers;
using Microsoft.Data.SqlClient;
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
    ///     error. That is data loss, which is strictly worse than a slow query. So: keys only,
    ///     where the value is an identifier rather than free text.
    ///     </para>
    /// </summary>
    public class ParameterTypingTests
    {
        private static TableDescriptor Describe(Type type)
        {
            TestProviders.RegisterSqlServer();
            var formatter = CommandBuilderFactory.GetCommandBuilder(new SqlConnection()).DatabaseFormatter;
            return TableDescriptorFactory.Create(type, formatter);
        }

        private static ColumnDescriptor Column(Type type, string name)
            => Describe(type).Columns.Single(c => c.Name == name);

        [Theory]
        [InlineData("cust-1", DbType.AnsiString, 8000)]
        [InlineData("", DbType.AnsiString, 8000)]
        [InlineData("\u00e9t\u00e9", DbType.String, 4000)]
        [InlineData("cust-\u6587", DbType.String, 4000)]
        [InlineData("cust-\u007f", DbType.AnsiString, 8000)]
        [InlineData("cust-\u0080", DbType.String, 4000)]
        public void A_key_value_is_declared_as_ansi_only_when_it_is_ascii(string value, DbType type, int size)
        {
            var parameter = ParameterDeclaration.Bind(new SqlCommand(), "Id", Column(typeof(Customer), "Id"), value);

            Assert.Equal((type, size), (parameter.DbType, parameter.Size));
        }

        //A value longer than the longest sized declaration is declared max, of its own type.
        [Theory]
        [InlineData('a', 8000, DbType.AnsiString, 8000)]
        [InlineData('a', 8001, DbType.AnsiString, -1)]
        [InlineData('\u00e9', 4000, DbType.String, 4000)]
        [InlineData('\u00e9', 4001, DbType.String, -1)]
        [InlineData('\u00e9', 8001, DbType.String, -1)]
        public void A_long_key_value_is_declared_as_max(char character, int length, DbType type, int size)
        {
            var parameter = ParameterDeclaration.Bind(new SqlCommand(), "Id", Column(typeof(Customer), "Id"), new string(character, length));

            Assert.Equal((type, size), (parameter.DbType, parameter.Size));
        }

        [Fact]
        public void A_string_key_binds_as_ansi()
        {
            var dbType = ParameterTyping.DbTypeFor(Column(typeof(Customer), "Id"), "cust-1");

            Assert.Equal(DbType.AnsiString, dbType);
        }

        [Fact]
        public void A_string_column_that_is_not_a_key_is_left_alone()
        {
            //The guard against data loss. Name is free text and genuinely nvarchar. An ASCII value,
            //so that the column decides and not the characters.
            var dbType = ParameterTyping.DbTypeFor(Column(typeof(Customer), "Name"), "Renee");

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
            //A key column that is genuinely nvarchar is compared as such, without a conversion.
            //TypeName is where the schema says so, and it is already carried into the descriptor.
            var dbType = ParameterTyping.DbTypeFor(Column(typeof(UnicodeKeyedRow), "Slug"), "cafe");

            Assert.Null(dbType);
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
