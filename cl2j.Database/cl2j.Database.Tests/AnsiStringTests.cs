using System.Data;
using System.Data.Common;
using System.Reflection;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;
using cl2j.Database.Helpers;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     <see cref="AnsiString"/> without a server: what a property of an anonymous parameter object
    ///     and a hole of <c>Sql(...)</c> bind to. The plan it changes is proved in
    ///     <c>AnsiParameterPlanTests</c>, and the round trips are in the shared integration suite
    ///     (<c>AnsiParameterTestsBase</c>).
    /// </summary>
    public class AnsiStringTests
    {
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        //The path every object parameter takes: one column per property, its value read from the object.
        private static SqlParameter Bind(object param, string name)
        {
            var formatter = TestProviders.SqlServerBuilder().DatabaseFormatter;
            var column = TableDescriptorFactory.Create(param.GetType(), formatter).Columns.Single(c => c.Name == name);
            return (SqlParameter)ParameterDeclaration.Bind(new SqlCommand(), name, column, column.Property.GetValue(param));
        }

        #region An anonymous parameter object

        [Fact]
        public void An_AnsiString_property_is_bound_as_varchar_at_the_ansi_size()
        {
            var parameter = Bind(new { Code = new AnsiString("code-007") }, "Code");

            Assert.Equal(DbType.AnsiString, parameter.DbType);
            Assert.Equal(SqlDbType.VarChar, parameter.SqlDbType);
            Assert.Equal("code-007", parameter.Value);
            Assert.Equal(8000, parameter.Size);
        }

        [Fact]
        public void A_plain_string_property_is_still_bound_as_nvarchar()
        {
            var parameter = Bind(new { Code = "code-007" }, "Code");

            Assert.Equal(SqlDbType.NVarChar, parameter.SqlDbType);
            Assert.Equal(4000, parameter.Size);
        }

        [Fact]
        public void Strings_of_different_lengths_are_declared_alike()
        {
            var shortOne = Bind(new { Code = new AnsiString("a") }, "Code");
            var longOne = Bind(new { Code = new AnsiString("abcdefghij") }, "Code");

            Assert.Equal(shortOne.Size, longOne.Size);
        }

        [Fact]
        public void A_value_longer_than_the_ansi_size_is_declared_max_and_kept_whole()
        {
            //A declaration smaller than the value is not an error to SqlClient: it sends the first
            //Size characters and says nothing.
            var text = new string('a', 8001);

            var parameter = Bind(new { Code = new AnsiString(text) }, "Code");

            Assert.Equal(-1, parameter.Size);
            Assert.Equal(text, parameter.Value);
        }

        [Fact]
        public void A_value_at_the_ansi_size_still_fits_it()
        {
            var parameter = Bind(new { Code = new AnsiString(new string('a', 8000)) }, "Code");

            Assert.Equal(8000, parameter.Size);
        }

        [Fact]
        public void A_Length_is_the_declared_size()
        {
            var parameter = Bind(new { Code = new AnsiString("abc", 20) }, "Code");

            Assert.Equal(SqlDbType.VarChar, parameter.SqlDbType);
            Assert.Equal(20, parameter.Size);
        }

        [Fact]
        public void A_Length_equal_to_the_value_is_accepted()
        {
            var parameter = Bind(new { Code = new AnsiString("abc", 3) }, "Code");

            Assert.Equal(3, parameter.Size);
            Assert.Equal("abc", parameter.Value);
        }

        [Theory]
        [InlineData(8001)]
        [InlineData(20000)]
        public void A_Length_above_8000_is_the_declared_size_as_it_is(int length)
        {
            //Whether SqlClient sends that as varchar(max) is the provider's to say: the integration
            //tests write a value through it. The library neither refuses nor changes it.
            var parameter = Bind(new { Code = new AnsiString("abc", length) }, "Code");

            Assert.Equal(SqlDbType.VarChar, parameter.SqlDbType);
            Assert.Equal(length, parameter.Size);
        }

        [Fact]
        public void An_empty_AnsiString_is_an_empty_text_and_not_a_null()
        {
            var parameter = Bind(new { Code = new AnsiString("") }, "Code");

            Assert.Equal(SqlDbType.VarChar, parameter.SqlDbType);
            Assert.Equal("", parameter.Value);
            Assert.Equal(8000, parameter.Size);
        }

        [Fact]
        public void A_Length_of_minus_one_declares_max()
        {
            var parameter = Bind(new { Code = new AnsiString("abc", -1) }, "Code");

            Assert.Equal(-1, parameter.Size);
        }

        [Fact]
        public void A_Length_shorter_than_the_value_is_refused_rather_than_cutting_it()
        {
            var thrown = Assert.Throws<ArgumentException>(() => Bind(new { Code = new AnsiString("abcdef", 3) }, "Code"));

            Assert.Contains("'Code'", thrown.Message, StringComparison.Ordinal);
            Assert.Contains("3", thrown.Message, StringComparison.Ordinal);
            Assert.Contains("6", thrown.Message, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-2)]
        public void A_Length_that_is_neither_positive_nor_minus_one_is_refused(int length)
        {
            var thrown = Assert.Throws<ArgumentException>(() => Bind(new { Code = new AnsiString("abc", length) }, "Code"));

            Assert.Contains("-1", thrown.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void A_null_value_is_a_database_null_declared_as_an_ansi_string()
        {
            var parameter = Bind(new { Code = new AnsiString(null) }, "Code");

            Assert.Equal(DBNull.Value, parameter.Value);
            Assert.Equal(SqlDbType.VarChar, parameter.SqlDbType);
            Assert.Equal(8000, parameter.Size);
        }

        [Fact]
        public void A_null_value_takes_the_Length_too()
        {
            var parameter = Bind(new { Code = new AnsiString(null, 20) }, "Code");

            Assert.Equal(20, parameter.Size);
        }

        [Fact]
        public void A_nullable_AnsiString_that_is_null_is_a_database_null_declared_as_an_ansi_string()
        {
            var parameter = Bind(new { Code = (AnsiString?)null }, "Code");

            Assert.Equal(DBNull.Value, parameter.Value);
            Assert.Equal(SqlDbType.VarChar, parameter.SqlDbType);
            Assert.Equal(8000, parameter.Size);
        }

        [Fact]
        public void A_nullable_AnsiString_with_a_value_is_bound_as_varchar()
        {
            var parameter = Bind(new { Code = (AnsiString?)new AnsiString("abc", 10) }, "Code");

            Assert.Equal(SqlDbType.VarChar, parameter.SqlDbType);
            Assert.Equal("abc", parameter.Value);
            Assert.Equal(10, parameter.Size);
        }

        [Fact]
        public void There_is_no_implicit_conversion_from_string()
        {
            //An implicit conversion would make a plain string ANSI by accident, and an ANSI
            //parameter drops the characters its code page does not hold.
            var conversions = typeof(AnsiString).GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Where(method => method.Name is "op_Implicit" or "op_Explicit");

            Assert.Empty(conversions);
        }

        #endregion

        #region On a database

        [Fact]
        public async Task An_AnsiString_property_of_the_parameter_object_of_Execute_reaches_the_command_as_an_ansi_parameter()
        {
            var database = NewDatabase();

            await database.Execute("DELETE FROM t WHERE Code = @Code", new { Code = new AnsiString("code-007", 20) }, TestContext.Current.CancellationToken);

            var parameter = SingleParameter(database);
            Assert.Equal("Code", parameter.ParameterName);
            Assert.Equal((DbType.AnsiString, "code-007", 20), (parameter.DbType, parameter.Value, parameter.Size));
        }

        [Fact]
        public async Task An_AnsiString_hole_of_Sql_is_bound_as_an_ansi_parameter()
        {
            var database = NewDatabase();
            var code = new AnsiString("code-007");

            await database.Sql($"DELETE FROM t WHERE Code = {code}").Execute(Token);

            var parameter = SingleParameter(database);
            Assert.Equal("p0", parameter.ParameterName);
            Assert.Equal((DbType.AnsiString, "code-007", 8000), (parameter.DbType, parameter.Value, parameter.Size));
        }

        [Fact]
        public void An_AnsiString_hole_renders_as_a_placeholder_holding_the_AnsiString()
        {
            var database = NewDatabase();
            var code = new AnsiString("code-007", 20);

            var rendered = database.Sql($"DELETE FROM t WHERE Code = {code}").Render(new CodeBuilder());

            Assert.Equal("DELETE FROM t WHERE Code = @p0", rendered.Text);
            Assert.Equal(new AnsiString("code-007", 20), Assert.Single(rendered.Parameters).Value);
        }

        [Fact]
        public async Task A_hole_typed_as_object_that_holds_an_AnsiString_is_bound_as_an_ansi_parameter()
        {
            var database = NewDatabase();
            object code = new AnsiString("code-007");

            await database.Sql($"DELETE FROM t WHERE Code = {code}").Execute(Token);

            Assert.Equal(DbType.AnsiString, SingleParameter(database).DbType);
        }

        [Fact]
        public async Task A_null_nullable_AnsiString_hole_binds_DBNull_as_an_ansi_string()
        {
            var database = NewDatabase();
            AnsiString? none = null;

            await database.Sql($"DELETE FROM t WHERE ({none} IS NULL OR Code = {none})").Execute(Token);

            var parameters = Assert.Single(Assert.Single(database.Connections).Commands).Parameters.Cast<DbParameter>().ToList();
            Assert.Equal(2, parameters.Count);
            Assert.All(parameters, parameter =>
            {
                Assert.Equal(DBNull.Value, parameter.Value);
                Assert.Equal((DbType.AnsiString, 8000), (parameter.DbType, parameter.Size));
            });
        }

        [Fact]
        public async Task A_hole_with_a_Length_shorter_than_the_value_is_refused_and_binds_nothing()
        {
            var database = NewDatabase();
            var code = new AnsiString("abcdef", 3);

            var thrown = await Assert.ThrowsAsync<ArgumentException>(() => database.Sql($"DELETE FROM t WHERE Code = {code}").Execute(Token));

            Assert.Contains("'p0'", thrown.Message, StringComparison.Ordinal);
            Assert.Empty(Assert.Single(database.Connections).Commands.SelectMany(command => command.Parameters.Cast<DbParameter>()));
        }

        [Fact]
        public async Task A_plain_string_hole_is_still_bound_as_unicode()
        {
            var database = NewDatabase();
            var code = "code-007";

            await database.Sql($"DELETE FROM t WHERE Code = {code}").Execute(Token);

            Assert.Equal((DbType.String, 4000), (SingleParameter(database).DbType, SingleParameter(database).Size));
        }

        private static DbParameter SingleParameter(AnsiDatabase database)
            => Assert.Single(Assert.Single(Assert.Single(database.Connections).Commands).Parameters.Cast<DbParameter>());

        private static AnsiDatabase NewDatabase() => new(new CodeBuilder());

        /// <summary>The test provider, taking the connection of these tests.</summary>
        private sealed class CodeBuilder : TestProviderCommandBuilder
        {
        }

        /// <summary>A database with a command builder, whose connections accept any command.</summary>
        private sealed class AnsiDatabase(ICommandBuilder commandBuilder)
            : BaseDatabase(commandBuilder, new DatabaseOptions(), NullLogger.Instance)
        {
            public List<RecordingDbConnection> Connections { get; } = [];

            protected override Task<DbConnection> CreateConnection()
            {
                var connection = new RecordingDbConnection();
                Connections.Add(connection);
                return Task.FromResult<DbConnection>(connection);
            }
        }

        #endregion
    }
}
