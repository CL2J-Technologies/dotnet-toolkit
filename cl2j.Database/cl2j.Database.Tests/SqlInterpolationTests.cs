using System.Data;
using System.Data.Common;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;
using cl2j.Database.Exceptions;
using cl2j.Database.Domain;
using cl2j.Database.MySql;
using cl2j.Database.PostgreSql;
using cl2j.Database.SqlServer;
using cl2j.Database.TypeHandlers;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using SessionConnection = cl2j.Database.Tests.DatabaseSessionTests.SessionConnection;
using SessionLogger = cl2j.Database.Tests.DatabaseSessionTests.SessionLogger;
using SessionTransaction = cl2j.Database.Tests.DatabaseSessionTests.SessionTransaction;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     <c>Sql(...)</c> without a server: what an interpolated string renders to (the text with one
    ///     placeholder per hole, and the values beside it), what it refuses, and how a statement runs
    ///     on a database and on a session: the connection, the transaction, the command builder and the
    ///     logs. The round trips are in the shared integration suite (<c>InterpolatedSqlTestsBase</c>).
    /// </summary>
    public class SqlInterpolationTests
    {
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        private const string Select = "SELECT `Id`, `Label` FROM `sales`.`Parcels`";

        #region Rendering

        [Fact]
        public void Literals_only_render_as_they_are_with_no_parameter()
        {
            var rendered = NewDatabase().Sql($"SELECT `Id` FROM `sales`.`Parcels`").Render(new SqlBuilder());

            Assert.Equal("SELECT `Id` FROM `sales`.`Parcels`", rendered.Text);
            Assert.Empty(rendered.Parameters);
        }

        [Fact]
        public void One_hole_becomes_one_parameter_named_by_the_convention_of_the_command_builder()
        {
            var id = 42;

            var rendered = NewDatabase().Sql($"SELECT `Id` FROM `sales`.`Parcels` WHERE `Id` = {id}").Render(new SqlBuilder());

            Assert.Equal("SELECT `Id` FROM `sales`.`Parcels` WHERE `Id` = @p0", rendered.Text);
            var parameter = Assert.Single(rendered.Parameters);
            Assert.Equal("p0", parameter.Name);
            Assert.Equal(42, parameter.Value);
        }

        [Fact]
        public void Several_holes_become_parameters_in_order_and_a_value_used_twice_is_two_parameters()
        {
            var label = "crate";
            var low = 3;
            var high = 9;

            var rendered = NewDatabase().Sql($"WHERE `Label` = {label} AND `Id` BETWEEN {low} AND {high} OR `Label` = {label}").Render(new SqlBuilder());

            Assert.Equal("WHERE `Label` = @p0 AND `Id` BETWEEN @p1 AND @p2 OR `Label` = @p3", rendered.Text);
            Assert.Equal(["p0", "p1", "p2", "p3"], rendered.Parameters.Select(p => p.Name));
            Assert.Equal(["crate", 3, 9, "crate"], rendered.Parameters.Select(p => p.Value));
        }

        public static TheoryData<Type, object> HoleValues => new()
        {
            { typeof(string), "text" },
            { typeof(int), 7 },
            { typeof(long), 7L },
            { typeof(short), (short)7 },
            { typeof(byte), (byte)7 },
            { typeof(bool), true },
            { typeof(decimal), 12.5m },
            { typeof(double), 1.25d },
            { typeof(float), 1.5f },
            { typeof(char), 'c' },
            { typeof(Guid), Guid.Parse("6f0c2a0e-6c4f-4b1e-9a4c-2a5b1f1d9c11") },
            { typeof(DateTime), new DateTime(2026, 12, 11, 10, 30, 0, DateTimeKind.Utc) },
            { typeof(DateTimeOffset), new DateTimeOffset(2026, 12, 11, 10, 30, 0, TimeSpan.FromHours(-5)) },
            { typeof(TimeSpan), TimeSpan.FromMinutes(90) },
            { typeof(DateOnly), new DateOnly(2026, 12, 11) },
            { typeof(TimeOnly), new TimeOnly(10, 30) },
            { typeof(byte[]), new byte[] { 1, 2, 3 } },
        };

        [Theory]
        [MemberData(nameof(HoleValues))]
        public async Task A_hole_of_each_supported_type_is_bound_as_a_parameter_holding_the_value_of_that_type(Type type, object value)
        {
            var database = NewDatabase();

            await database.Sql($"DELETE FROM `sales`.`Parcels` WHERE `Value` = {value}").Execute(Token);

            var command = Assert.Single(Assert.Single(database.Connections).Commands);
            Assert.Equal("DELETE FROM `sales`.`Parcels` WHERE `Value` = @p0", command.CommandText);
            var parameter = Assert.Single(command.Parameters.Cast<DbParameter>());
            Assert.Equal("p0", parameter.ParameterName);
            Assert.Equal(value, parameter.Value);
            Assert.IsType(type, parameter.Value);
        }

        [Fact]
        public async Task A_typed_hole_keeps_its_type_a_nullable_with_a_value_included()
        {
            var database = NewDatabase();
            int? quantity = 5;
            var when = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Unspecified);

            await database.Sql($"UPDATE `x` SET `q` = {quantity}, `w` = {when}").Execute(Token);

            var parameters = Assert.Single(Assert.Single(database.Connections).Commands).Parameters.Cast<DbParameter>().ToList();
            Assert.Equal(5, parameters[0].Value);
            //As every parameter the library binds: a DateTime is declared datetime2.
            Assert.Equal(DbType.DateTime2, parameters[1].DbType);
            Assert.Equal(when, parameters[1].Value);
        }

        [Fact]
        public async Task An_enum_hole_is_bound_as_its_Int32_value()
        {
            var database = NewDatabase();

            await database.Sql($"UPDATE `x` SET `d` = {DayOfWeek.Friday}").Execute(Token);

            var parameter = Assert.Single(Assert.Single(Assert.Single(database.Connections).Commands).Parameters.Cast<DbParameter>());
            Assert.Equal(5, parameter.Value);
            Assert.Equal(DbType.Int32, parameter.DbType);
        }

        [Fact]
        public async Task A_null_hole_binds_DBNull()
        {
            var database = NewDatabase();
            string? label = null;
            int? quantity = null;

            await database.Sql($"UPDATE `x` SET `Label` = {label}, `q` = {quantity}, `o` = {null}").Execute(Token);

            var command = Assert.Single(Assert.Single(database.Connections).Commands);
            Assert.Equal("UPDATE `x` SET `Label` = @p0, `q` = @p1, `o` = @p2", command.CommandText);
            Assert.All(command.Parameters.Cast<DbParameter>(), parameter => Assert.Equal(DBNull.Value, parameter.Value));
        }

        [Fact]
        public void A_value_holding_a_quote_and_braces_is_a_parameter_and_doubled_braces_of_the_text_reach_SQL_as_one()
        {
            var text = "it's {not} a hole";

            var rendered = NewDatabase().Sql($"SELECT '{{literal}}', 'it''s' WHERE `Label` = {text}").Render(new SqlBuilder());

            Assert.Equal("SELECT '{literal}', 'it''s' WHERE `Label` = @p0", rendered.Text);
            Assert.Equal("it's {not} a hole", Assert.Single(rendered.Parameters).Value);
        }

        [Fact]
        public void An_injection_attempt_in_a_hole_is_a_value_not_text()
        {
            var attack = "' OR 1=1 --";

            var rendered = NewDatabase().Sql($"SELECT `Id` FROM `x` WHERE `Label` = {attack}").Render(new SqlBuilder());

            Assert.Equal("SELECT `Id` FROM `x` WHERE `Label` = @p0", rendered.Text);
            Assert.DoesNotContain("OR 1=1", rendered.Text, StringComparison.Ordinal);
            Assert.Equal(attack, Assert.Single(rendered.Parameters).Value);
        }

        [Fact]
        public void A_constant_string_hole_is_still_a_parameter()
        {
            const string Label = "fixed";

            var rendered = NewDatabase().Sql($"SELECT `Id` FROM `x` WHERE `Label` = {Label}").Render(new SqlBuilder());

            Assert.Equal("SELECT `Id` FROM `x` WHERE `Label` = @p0", rendered.Text);
            Assert.Equal("fixed", Assert.Single(rendered.Parameters).Value);
        }

        [Fact]
        public void A_name_the_text_already_uses_is_never_generated_whatever_its_case()
        {
            //A batch that declares its own @p0, and one that writes @P_0: the generated names step
            //aside, so that no hole is read as the variable of the text, nor the other way round.
            var value = 1;

            var declared = NewDatabase().Sql($"DECLARE @p0 INT = {value}; SELECT @p0").Render(new SqlBuilder());
            var both = NewDatabase().Sql($"DECLARE @p0 INT; DECLARE @P_0 INT = {value}; SELECT @p0").Render(new SqlBuilder());

            Assert.Equal("DECLARE @p0 INT = @p_0; SELECT @p0", declared.Text);
            Assert.Equal("p_0", Assert.Single(declared.Parameters).Name);
            Assert.Equal("DECLARE @p0 INT; DECLARE @P_0 INT = @p__0; SELECT @p0", both.Text);
            Assert.Equal("p__0", Assert.Single(both.Parameters).Name);
        }

        [Fact]
        public void A_provider_whose_placeholder_does_not_carry_the_name_gets_its_own_placeholder()
        {
            //A positional placeholder, such as ODBC's ?, names nothing a text could already use: the
            //question marks of the text do not change the names, and rendering ends.
            var builder = new SqlBuilder { ParameterMarker = _ => "?" };
            var value = 4;

            var rendered = NewDatabase().Sql($"SELECT '?' WHERE `Id` = {value}").Render(builder);

            Assert.Equal("SELECT '?' WHERE `Id` = ?", rendered.Text);
            Assert.Equal("p0", Assert.Single(rendered.Parameters).Name);
        }

        public static TheoryData<string> Providers => ["SqlServer", "MySql", "PostgreSql"];

        [Theory]
        [MemberData(nameof(Providers))]
        public void Each_provider_names_the_parameters_with_its_own_marker(string provider)
        {
            var builder = ProviderBuilder(provider);
            var id = 1;
            var label = "a";

            var rendered = NewDatabase().Sql($"SELECT 1 WHERE Id = {id} AND Label = {label}").Render(builder);

            Assert.Equal($"SELECT 1 WHERE Id = {builder.DatabaseFormatter.FormatParameterName("p0")} AND Label = {builder.DatabaseFormatter.FormatParameterName("p1")}", rendered.Text);
            Assert.Equal("SELECT 1 WHERE Id = @p0 AND Label = @p1", rendered.Text);
        }

        [Fact]
        public void A_hole_is_rendered_with_the_column_a_property_of_its_type_has_and_the_value_it_was_given()
        {
            var builder = TypeHandlerHarness.SqlServer();
            var email = new Email("a@example.com");
            int? count = 3;
            var plain = 4;

            var rendered = NewDatabase().Sql($"SELECT 1 WHERE Email = {email} AND Count = {count} AND Plain = {plain} AND Other = {null}").Render(builder);

            var columns = rendered.Parameters.Select(p => p.Column).ToList();
            Assert.IsType<EmailHandler>(columns[0]!.TypeHandler);
            Assert.Equal(typeof(Email), columns[0]!.Property.PropertyType);
            Assert.Null(columns[1]!.TypeHandler);
            Assert.Equal(typeof(int?), columns[1]!.Property.PropertyType);
            Assert.Equal(typeof(int), columns[2]!.Property.PropertyType);
            Assert.Null(columns[3]);
            //What the handler stores, converted as the statement is rendered.
            Assert.Equal("a@example.com", rendered.Parameters[0].Value);
            Assert.Equal(3, rendered.Parameters[1].Value);
        }

        [Fact]
        public void A_hole_known_only_as_an_object_is_served_by_the_type_of_its_value()
        {
            var builder = TypeHandlerHarness.SqlServer();
            object email = new Email("a@example.com");
            object count = 3;
            IComparable text = "text";

            var rendered = NewDatabase().Sql($"SELECT 1 WHERE Email = {email} AND Count = {count} AND Text = {text}").Render(builder);

            var types = rendered.Parameters.Select(p => p.Column!.Property.PropertyType).ToList();
            Assert.Equal([typeof(Email), typeof(int), typeof(string)], types);
        }

        [Fact]
        public async Task A_statement_runs_again_with_the_same_text_and_values()
        {
            var database = NewDatabase();
            var id = 8;
            var statement = database.Sql($"DELETE FROM `x` WHERE `Id` = {id}");

            await statement.Execute(Token);
            await statement.Execute(Token);

            var commands = database.Connections.SelectMany(c => c.Commands).ToList();
            Assert.Equal(2, commands.Count);
            Assert.All(commands, command =>
            {
                Assert.Equal("DELETE FROM `x` WHERE `Id` = @p0", command.CommandText);
                Assert.Equal(8, Assert.Single(command.Parameters.Cast<DbParameter>()).Value);
            });
        }

        #endregion

        #region Refused holes

        [Fact]
        public void A_format_specifier_on_a_hole_is_refused()
        {
            var database = NewDatabase();
            var amount = 12.5m;

            var thrown = Assert.Throws<ArgumentException>(() => database.Sql($"SELECT {amount:N2}"));

            Assert.Contains("format", thrown.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("N2", thrown.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void An_alignment_on_a_hole_is_refused()
        {
            var database = NewDatabase();
            var amount = 12.5m;

            var thrown = Assert.Throws<ArgumentException>(() => database.Sql($"SELECT {amount,10}"));

            Assert.Contains("alignment", thrown.Message, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void An_alignment_and_a_format_specifier_on_a_hole_are_refused()
        {
            var database = NewDatabase();
            var amount = 12.5m;

            var thrown = Assert.Throws<ArgumentException>(() => database.Sql($"SELECT {amount,10:N2}"));

            Assert.Contains("alignment", thrown.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("N2", thrown.Message, StringComparison.Ordinal);
        }

        public static TheoryData<string, object> Collections => new()
        {
            { "Int32[]", Enumerable.Range(1, 3).ToArray() },
            { "List`1", new List<string> { "a", "b" } },
            { "Char[]", "ab".ToCharArray() },
            { "HashSet`1", new HashSet<int> { 1, 2 } },
        };

        [Theory]
        [MemberData(nameof(Collections))]
        public void A_collection_hole_is_refused_naming_its_type_and_QueryKeys(string typeName, object values)
        {
            var database = NewDatabase();

            var thrown = Assert.Throws<ArgumentException>(() => database.Sql($"SELECT 1 WHERE `Id` IN ({values})"));

            Assert.Contains("Table<T>().QueryKeys", thrown.Message, StringComparison.Ordinal);
            Assert.Contains($"('{typeName}')", thrown.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void A_handler_that_no_interpolated_string_built_is_refused()
        {
            var database = NewDatabase();
            var handler = default(SqlInterpolatedStringHandler);

            //A ref local cannot be captured by the lambda of Assert.Throws.
            ArgumentException? thrown = null;
            try
            {
                database.Sql(ref handler);
            }
            catch (ArgumentException ex)
            {
                thrown = ex;
            }

            Assert.NotNull(thrown);
        }

        //What follows a hole on the same line would be read as the rest of its parameter name on at
        //least one provider: letters and digits everywhere, _ $ @ # . on one driver or another.
        [Fact]
        public void A_hole_followed_by_a_character_that_continues_its_parameter_name_is_refused()
        {
            var database = NewDatabase();
            var a = 1;
            var cases = new (string Text, Func<SqlStatement> Build)[]
            {
                ("1", () => database.Sql($"SELECT {a}1")),
                ("x", () => database.Sql($"SELECT {a}x")),
                ("_", () => database.Sql($"SELECT {a}_")),
                ("$", () => database.Sql($"SELECT {a}$")),
                ("@", () => database.Sql($"SELECT {a}@")),
                ("#", () => database.Sql($"SELECT {a}#")),
                (".", () => database.Sql($"SELECT {a}.")),
                ("é", () => database.Sql($"SELECT {a}é")),
            };

            Assert.All(cases, @case =>
            {
                var thrown = Assert.Throws<ArgumentException>(@case.Build);
                Assert.Contains("hole 0", thrown.Message, StringComparison.Ordinal);
                Assert.Contains($"'{@case.Text}'", thrown.Message, StringComparison.Ordinal);
                Assert.Contains("add a space or an operator", thrown.Message, StringComparison.Ordinal);
            });
        }

        [Fact]
        public void A_digit_after_the_second_of_eleven_holes_is_refused_rather_than_read_as_the_eleventh()
        {
            //@p1 followed by 0 would be @p10, the name of the eleventh hole: another value, silently.
            var database = NewDatabase();
            int v0 = 0, v1 = 1, v2 = 2, v3 = 3, v4 = 4, v5 = 5, v6 = 6, v7 = 7, v8 = 8, v9 = 9, v10 = 10;

            var thrown = Assert.Throws<ArgumentException>(() => database.Sql($"VALUES ({v0}, {v1}0, {v2}, {v3}, {v4}, {v5}, {v6}, {v7}, {v8}, {v9}, {v10})"));

            Assert.Contains("hole 1", thrown.Message, StringComparison.Ordinal);
            Assert.Contains("'0'", thrown.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void Two_adjacent_holes_are_refused()
        {
            //@p0@p1 is one name to SQL Server, which reads @ inside a name.
            var database = NewDatabase();
            var a = 1;
            var b = 2;

            var thrown = Assert.Throws<ArgumentException>(() => database.Sql($"SELECT {a}{b}"));

            Assert.Contains("hole 1", thrown.Message, StringComparison.Ordinal);
            Assert.Contains("add a space or an operator", thrown.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void A_hole_followed_by_a_space_a_parenthesis_a_comma_an_operator_a_cast_or_nothing_is_accepted()
        {
            var database = NewDatabase();
            var a = 1;
            var builder = new SqlBuilder();

            Assert.Equal("IN (@p0)", database.Sql($"IN ({a})").Render(builder).Text);
            Assert.Equal("VALUES (@p0, 2)", database.Sql($"VALUES ({a}, 2)").Render(builder).Text);
            Assert.Equal("= @p0 AND", database.Sql($"= {a} AND").Render(builder).Text);
            Assert.Equal("= @p0", database.Sql($"= {a}").Render(builder).Text);
            Assert.Equal("= @p0::int", database.Sql($"= {a}::int").Render(builder).Text);
            Assert.Equal("= @p0+1;", database.Sql($"= {a}+1;").Render(builder).Text);
            Assert.Equal("= @p0\nAND", database.Sql($"= {a}\nAND").Render(builder).Text);
        }

        [Fact]
        public void A_hole_enclosed_in_quotes_is_refused()
        {
            //'@p0' would be the text of the placeholder, never the value.
            var database = NewDatabase();
            var name = "crate";

            var thrown = Assert.Throws<ArgumentException>(() => database.Sql($"SELECT 1 WHERE `Label` = '{name}'"));

            Assert.Contains("hole 0", thrown.Message, StringComparison.Ordinal);
            Assert.Contains("already a parameter", thrown.Message, StringComparison.Ordinal);
            Assert.Contains("drop the quotes", thrown.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void An_apostrophe_elsewhere_in_the_text_is_accepted()
        {
            //Only the literals right beside the hole are looked at: no quote is tracked across the text.
            var database = NewDatabase();
            var x = 1;
            var builder = new SqlBuilder();

            var commented = database.Sql($"-- don't\nSELECT 1 WHERE `Id` = {x}").Render(builder);
            var escaped = database.Sql($"SELECT 1 WHERE `Label` = 'it''s' AND `Id` = {x}").Render(builder);
            var after = database.Sql($"SELECT 1 WHERE `Id` = {x} AND `Label` = 'it''s'").Render(builder);

            Assert.Equal("-- don't\nSELECT 1 WHERE `Id` = @p0", commented.Text);
            Assert.Equal("SELECT 1 WHERE `Label` = 'it''s' AND `Id` = @p0", escaped.Text);
            Assert.Equal("SELECT 1 WHERE `Id` = @p0 AND `Label` = 'it''s'", after.Text);
        }

        #endregion

        #region Typed nulls

        //A null hole is declared as a value of its static type would be, so that one text serves
        //with and without a value: one plan on SQL Server, and a type PostgreSQL can read.
        private static async Task<(SqlParameter WithValue, SqlParameter WithNull)> Declared<T>(ICommandBuilder builder, T value, T none)
        {
            var database = new SqlDatabase(builder) { ParameterFactory = () => new SqlParameter() };

            await database.Sql($"UPDATE `x` SET `a` = {value}").Execute(Token);
            await database.Sql($"UPDATE `x` SET `a` = {none}").Execute(Token);

            var parameters = database.Connections.Select(c => (SqlParameter)Assert.Single(c.Commands).Parameters[0]).ToList();
            Assert.Equal(DBNull.Value, parameters[1].Value);
            return (parameters[0], parameters[1]);
        }

        private static void SameDeclaration((SqlParameter WithValue, SqlParameter WithNull) pair)
        {
            Assert.Equal(pair.WithValue.SqlDbType, pair.WithNull.SqlDbType);
            Assert.Equal(pair.WithValue.Size, pair.WithNull.Size);
            Assert.Equal(pair.WithValue.Precision, pair.WithNull.Precision);
            Assert.Equal(pair.WithValue.Scale, pair.WithNull.Scale);
        }

        [Fact]
        public async Task A_null_hole_of_a_value_type_is_declared_as_a_value_of_its_type()
        {
            var builder = new SqlBuilder();

            SameDeclaration(await Declared<int?>(builder, 5, null));
            SameDeclaration(await Declared<long?>(builder, 5L, null));
            SameDeclaration(await Declared<bool?>(builder, true, null));
            SameDeclaration(await Declared<decimal?>(builder, 12.5m, null));
            SameDeclaration(await Declared<Guid?>(builder, Guid.NewGuid(), null));
            SameDeclaration(await Declared<DateTime?>(builder, new DateTime(2026, 12, 11, 0, 0, 0, DateTimeKind.Utc), null));
            SameDeclaration(await Declared<DayOfWeek?>(builder, DayOfWeek.Friday, null));
            Assert.Equal(SqlDbType.Int, (await Declared<int?>(builder, 5, null)).WithNull.SqlDbType);
        }

        [Fact]
        public async Task A_null_hole_of_a_reference_type_is_declared_as_a_value_of_its_type()
        {
            var builder = new SqlBuilder();

            var text = await Declared<string?>(builder, "a", null);
            var bytes = await Declared<byte[]?>(builder, [1, 2], null);

            SameDeclaration(text);
            Assert.Equal(SqlDbType.NVarChar, text.WithNull.SqlDbType);
            Assert.Equal(SqlDbType.VarBinary, bytes.WithNull.SqlDbType);
        }

        [Fact]
        public async Task A_null_hole_of_a_type_with_a_handler_is_declared_as_what_the_handler_stores()
        {
            var pair = await Declared<Email?>(TypeHandlerHarness.SqlServer(), new Email("a@example.com"), null);

            SameDeclaration(pair);
            Assert.Equal(SqlDbType.NVarChar, pair.WithNull.SqlDbType);
        }

        [Fact]
        public async Task A_null_hole_of_a_type_the_provider_cannot_declare_is_refused_as_a_null_property_of_that_type_is()
        {
            //SqlClient infers nothing from a struct of the application, and no handler serves it: as
            //for a property of that type, which a hole is bound as, the declaration fails and says so.
            var database = new SqlDatabase(new SqlBuilder()) { ParameterFactory = () => new SqlParameter() };
            Spot? none = null;

            var fromHole = await Assert.ThrowsAsync<ArgumentException>(() => database.Sql($"UPDATE `x` SET `a` = {none}").Execute(Token));
            var fromProperty = await Assert.ThrowsAsync<ArgumentException>(() => database.Execute("UPDATE `x` SET `a` = @a", new { a = none }));

            Assert.Equal(fromProperty.Message, fromHole.Message);
        }

        [Fact]
        public async Task An_untyped_null_hole_keeps_the_default_of_the_provider()
        {
            var database = new SqlDatabase(new SqlBuilder()) { ParameterFactory = () => new SqlParameter() };

            await database.Sql($"UPDATE `x` SET `a` = {null}").Execute(Token);

            var parameter = (SqlParameter)Assert.Single(Assert.Single(database.Connections).Commands).Parameters[0];
            Assert.Equal(DBNull.Value, parameter.Value);
            Assert.Equal(new SqlParameter().SqlDbType, parameter.SqlDbType);
        }

        #endregion

        #region A hole binds as a property of a parameter object does

        //A hole has no column, so the one a property of its type would have in an anonymous parameter
        //object is used: the handler, how its parameter is declared and prepared, all the same.
        private static async Task<(SqlParameter Hole, SqlParameter Property)> Bound<T>(ICommandBuilder builder, T value)
        {
            var database = new SqlDatabase(builder) { ParameterFactory = () => new SqlParameter() };

            await database.Sql($"UPDATE `x` SET `a` = {value}").Execute(Token);
            await database.Execute("UPDATE `x` SET `a` = @a", new { a = value });

            var parameters = database.Connections.Select(c => (SqlParameter)Assert.Single(c.Commands).Parameters[0]).ToList();
            return (parameters[0], parameters[1]);
        }

        private static void SameBinding((SqlParameter Hole, SqlParameter Property) pair)
        {
            Assert.Equal(pair.Property.Value, pair.Hole.Value);
            Assert.Equal(pair.Property.SqlDbType, pair.Hole.SqlDbType);
            Assert.Equal(pair.Property.DbType, pair.Hole.DbType);
            Assert.Equal(pair.Property.Size, pair.Hole.Size);
            Assert.Equal(pair.Property.Precision, pair.Hole.Precision);
            Assert.Equal(pair.Property.Scale, pair.Hole.Scale);
        }

        [Fact]
        public async Task A_hole_of_a_built_in_type_is_declared_as_a_property_of_that_type_is()
        {
            var builder = new SqlBuilder();

            SameBinding(await Bound(builder, "text"));
            SameBinding(await Bound(builder, new string('x', 5000)));
            SameBinding(await Bound(builder, 7));
            SameBinding(await Bound(builder, 7L));
            SameBinding(await Bound(builder, true));
            SameBinding(await Bound(builder, 12.5m));
            SameBinding(await Bound(builder, 123_456_789_012.5m));
            SameBinding(await Bound(builder, 1.25d));
            SameBinding(await Bound(builder, Guid.NewGuid()));
            SameBinding(await Bound(builder, new DateTime(2026, 12, 11, 10, 30, 0, DateTimeKind.Utc)));
            SameBinding(await Bound(builder, new DateTimeOffset(2026, 12, 11, 10, 30, 0, TimeSpan.FromHours(-5))));
            SameBinding(await Bound(builder, TimeSpan.FromMinutes(90)));
            SameBinding(await Bound(builder, DayOfWeek.Friday));
            SameBinding(await Bound(builder, new byte[] { 1, 2, 3 }));
            SameBinding(await Bound(builder, new AnsiString("code", 20)));
        }

        [Fact]
        public async Task A_null_hole_is_declared_as_a_null_property_of_that_type_is()
        {
            var builder = new SqlBuilder();

            SameBinding(await Bound<string?>(builder, null));
            SameBinding(await Bound<int?>(builder, null));
            SameBinding(await Bound<decimal?>(builder, null));
            SameBinding(await Bound<DateTime?>(builder, null));
            SameBinding(await Bound<DateTimeOffset?>(builder, null));
            SameBinding(await Bound<DayOfWeek?>(builder, null));
            SameBinding(await Bound<byte[]?>(builder, null));
            SameBinding(await Bound<AnsiString?>(builder, null));
        }

        [Fact]
        public async Task A_hole_of_a_type_with_a_handler_is_bound_as_a_property_of_that_type_is()
        {
            var builder = TypeHandlerHarness.SqlServer();

            var email = await Bound(builder, new Email("a@example.com"));
            var money = await Bound(builder, new Money(12.5m));
            var order = await Bound(builder, new OrderId(3));
            var none = await Bound<Email?>(builder, null);
            var nothing = await Bound<Money?>(builder, null);

            SameBinding(email);
            SameBinding(money);
            SameBinding(order);
            SameBinding(none);
            SameBinding(nothing);
            Assert.Equal("a@example.com", email.Hole.Value);
            Assert.Equal(12.5m, money.Hole.Value);
            Assert.Equal(3, order.Hole.Value);
            Assert.Equal(DBNull.Value, none.Hole.Value);
            Assert.Equal(SqlDbType.NVarChar, none.Hole.SqlDbType);
        }

        [Fact]
        public async Task A_hole_whose_value_is_known_only_as_an_object_goes_through_the_handler_of_its_type()
        {
            var builder = TypeHandlerHarness.SqlServer();
            object email = new Email("a@example.com");

            var pair = await Bound(builder, email);

            Assert.Equal("a@example.com", pair.Hole.Value);
        }

        [Fact]
        public async Task A_hole_is_prepared_by_its_handler_once_with_a_column_of_its_type()
        {
            var handler = new SizingHandler();
            var builder = TypeHandlerHarness.SqlServer(b => b.AddTypeHandler(handler));
            Sized? none = null;

            var pair = await Bound(builder, new Sized("a"));
            var nulled = await Bound(builder, none);

            SameBinding(pair);
            SameBinding(nulled);
            Assert.Equal(SizingHandler.Size, pair.Hole.Size);
            Assert.Equal(SizingHandler.Size, nulled.Hole.Size);
            Assert.Equal(DBNull.Value, nulled.Hole.Value);
            //A hole and a property each, for the value and for the null.
            Assert.Equal([typeof(Sized), typeof(Sized), typeof(Sized), typeof(Sized)], handler.Columns);
        }

        [Fact]
        public async Task A_hole_whose_handler_converts_a_built_in_type_is_converted_once()
        {
            var builder = TypeHandlerHarness.SqlServer(b => b.AddTypeHandler(new ExclaimingHandler()));

            var pair = await Bound(builder, "hey");

            SameBinding(pair);
            Assert.Equal("hey!", pair.Hole.Value);
        }

        [Fact]
        public async Task A_hole_is_served_by_the_type_mapper_of_the_database_as_a_property_is()
        {
            //Marked is registered nowhere: only the mapper serves it, by its type.
            var builder = TypeHandlerHarness.SqlServer(b => b.UseTypeMapper(ours => new MarkMapper(ours)));

            var pair = await Bound(builder, new Marked("x"));
            var none = await Bound<Marked?>(builder, null);

            SameBinding(pair);
            SameBinding(none);
            Assert.Equal("mark:x", pair.Hole.Value);
            Assert.Equal(DBNull.Value, none.Hole.Value);
            Assert.Equal(SqlDbType.NVarChar, none.Hole.SqlDbType);
        }

        [Fact]
        public async Task A_hole_is_never_taken_for_a_key_whatever_the_key_convention_says()
        {
            //A string property that is a key is declared as ANSI text. The value of a hole is not a key.
            var builder = TypeHandlerHarness.SqlServer(b => b.Conventions(c => c.Key(_ => true)));

            var pair = await Bound(builder, "text");

            SameBinding(pair);
            Assert.Equal(SqlDbType.NVarChar, pair.Hole.SqlDbType);
        }

        [Fact]
        public async Task A_hole_whose_handler_the_type_mapper_gives_for_another_type_is_refused_as_a_property_is()
        {
            var builder = TypeHandlerHarness.SqlServer(b => b.UseTypeMapper(ours => new WrongMapper(ours)));
            var database = new SqlDatabase(builder);
            var value = 5;

            var thrown = await Assert.ThrowsAsync<DatabaseException>(() => database.Sql($"UPDATE `x` SET `a` = {value}").Execute(Token));

            Assert.Contains("the handler 'ExclaimingHandler'", thrown.Message, StringComparison.Ordinal);
        }

        #endregion

        #region The string overloads keep their meaning

        [Fact]
        public async Task An_interpolated_string_passed_to_the_raw_Query_of_a_database_still_binds_to_its_string_overload()
        {
            //The text is interpolated by C#, as it always was: the value is in the SQL, and nothing is
            //bound. Sql(...) is a distinct entry so that this call does not silently change meaning.
            var database = NewDatabase();
            var id = 42;

            await database.Query<Parcel>($"{Select} WHERE `Id` = {id}");

            var command = Assert.Single(Assert.Single(database.Connections).Commands);
            Assert.Equal(Select + " WHERE `Id` = 42", command.CommandText);
            Assert.Empty(command.Parameters);
        }

        [Fact]
        public async Task An_interpolated_string_passed_to_the_raw_Query_of_a_session_still_binds_to_its_string_overload()
        {
            var database = NewDatabase();
            var id = 42;
            await using var session = await database.OpenSession(Token);

            await session.Query<Parcel>($"{Select} WHERE `Id` = {id}", cancellationToken: Token);

            var command = Assert.Single(Assert.Single(database.Connections).Commands);
            Assert.Equal(Select + " WHERE `Id` = 42", command.CommandText);
            Assert.Empty(command.Parameters);
        }

        [Fact]
        public void Only_Sql_takes_the_interpolated_handler()
        {
            var takers = new[] { typeof(IDatabase), typeof(IDatabaseSession), typeof(BaseDatabase), typeof(ConnectionExtensions), typeof(DatabaseTable<>) }
                .SelectMany(type => type.GetMethods())
                .Where(method => method.GetParameters().Any(p => (p.ParameterType.IsByRef ? p.ParameterType.GetElementType() : p.ParameterType) == typeof(SqlInterpolatedStringHandler)))
                .Select(method => $"{method.DeclaringType!.Name}.{method.Name}")
                .Order(StringComparer.Ordinal)
                .ToList();

            Assert.Equal(["BaseDatabase.Sql", "IDatabase.Sql", "IDatabaseSession.Sql"], takers);
        }

        #endregion

        #region Database

        [Fact]
        public async Task On_a_database_each_operation_opens_a_connection_and_disposes_it()
        {
            var database = NewDatabase(ParcelRows(2));
            var id = 1;
            var statement = database.Sql($"SELECT `Id`, `Label` FROM `sales`.`Parcels` WHERE `Id` >= {id}");

            Assert.Equal([1, 2], (await statement.Query<Parcel>(Token)).Select(p => p.Id));
            Assert.Equal(1, (await statement.QuerySingle<Parcel>(Token))!.Id);
            Assert.Equal([1, 2], await Read(statement.QueryStream<Parcel>(Token)));
            Assert.Equal(1, await database.Sql($"DELETE FROM `x` WHERE `Id` = {id}").Execute(Token));

            Assert.Equal(4, database.Connections.Count);
            Assert.All(database.Connections, connection =>
            {
                Assert.True(connection.WasDisposed);
                var command = Assert.Single(connection.Commands);
                Assert.Null(command.Transaction);
                Assert.Equal(1, Assert.Single(command.Parameters.Cast<DbParameter>()).Value);
            });
        }

        [Fact]
        public async Task A_stream_runs_nothing_until_it_is_enumerated()
        {
            var database = NewDatabase(ParcelRows(1));

            var rows = database.Sql($"SELECT `Id`, `Label` FROM `sales`.`Parcels`").QueryStream<Parcel>(Token);

            Assert.Empty(database.Connections);
            Assert.Equal([1], await Read(rows));
        }

        [Fact]
        public async Task On_a_database_the_trace_shows_the_text_with_its_placeholders_never_the_values()
        {
            var logger = new SessionLogger();
            var database = NewDatabase(ParcelRows(1), new DatabaseOptions { TraceLevel = LogLevel.Information }, logger);
            var secret = "hidden-value";

            await database.Sql($"SELECT `Id`, `Label` FROM `sales`.`Parcels` WHERE `Label` = {secret}").Query<Parcel>(Token);
            await database.Sql($"SELECT `Id`, `Label` FROM `sales`.`Parcels` WHERE `Label` = {secret}").QuerySingle<Parcel>(Token);
            await Read(database.Sql($"SELECT `Id`, `Label` FROM `sales`.`Parcels` WHERE `Label` = {secret}").QueryStream<Parcel>(Token));
            await database.Sql($"DELETE FROM `x` WHERE `Label` = {secret}").Execute(Token);

            Assert.Equal(4, logger.Entries.Count);
            Assert.All(logger.Entries, entry =>
            {
                Assert.Equal(LogLevel.Information, entry.Level);
                Assert.Contains("`Label` = @p0", entry.Message, StringComparison.Ordinal);
                Assert.DoesNotContain(secret, entry.Message, StringComparison.Ordinal);
            });
        }

        public static TheoryData<string> OperationNames => ["Query", "QuerySingle", "QueryStream", "Execute"];

        private static Task Run(SqlStatement statement, string operation) => operation switch
        {
            "Query" => statement.Query<Parcel>(Token),
            "QuerySingle" => statement.QuerySingle<Parcel>(Token),
            "QueryStream" => Read(statement.QueryStream<Parcel>(Token)),
            _ => statement.Execute(Token),
        };

        [Theory]
        [MemberData(nameof(OperationNames))]
        public async Task On_a_database_a_failure_is_logged_at_the_exception_level_with_the_text_and_never_the_values(string operation)
        {
            var logger = new SessionLogger();
            var failure = new InvalidOperationException("no server");
            var database = new SqlDatabase(new SqlBuilder(), new DatabaseOptions { ExceptionLevel = LogLevel.Warning }, logger) { CreateFailure = failure };
            var secret = "hidden-value";

            var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => Run(database.Sql($"SELECT `Id`, `Label` FROM `sales`.`Parcels` WHERE `Label` = {secret}"), operation));

            Assert.Same(failure, thrown);
            var entry = Assert.Single(logger.Entries);
            Assert.Equal(LogLevel.Warning, entry.Level);
            Assert.Same(failure, entry.Exception);
            Assert.Contains("Exception thrown", entry.Message, StringComparison.Ordinal);
            Assert.Contains("`Label` = @p0", entry.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, entry.Message, StringComparison.Ordinal);
        }

        [Theory]
        [MemberData(nameof(OperationNames))]
        public async Task On_a_database_a_cancelled_operation_is_not_logged_as_a_failure(string operation)
        {
            var logger = new SessionLogger();
            var database = new SqlDatabase(new SqlBuilder(), logger: logger) { CreateFailure = new OperationCanceledException() };
            using var cancelled = new CancellationTokenSource();
            await cancelled.CancelAsync();
            var statement = database.Sql($"SELECT `Id`, `Label` FROM `sales`.`Parcels`");

            Task call = operation switch
            {
                "Query" => statement.Query<Parcel>(cancelled.Token),
                "QuerySingle" => statement.QuerySingle<Parcel>(cancelled.Token),
                "QueryStream" => Read(statement.QueryStream<Parcel>(cancelled.Token)),
                _ => statement.Execute(cancelled.Token),
            };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);

            Assert.Empty(logger.Entries);
        }

        [Theory]
        [MemberData(nameof(OperationNames))]
        public async Task A_database_built_without_a_command_builder_refuses_Sql_naming_its_type_and_logs_it(string operation)
        {
            //Its command builder would have to be looked up from the connection: the static fallback
            //the new surface never uses.
            var logger = new SessionLogger();
            var database = new LegacyDatabase(logger);

            var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => Run(database.Sql($"SELECT `Id`, `Label` FROM `sales`.`Parcels`"), operation));

            Assert.Contains(nameof(LegacyDatabase), thrown.Message, StringComparison.Ordinal);
            Assert.Contains("Sql", thrown.Message, StringComparison.Ordinal);
            Assert.Same(thrown, Assert.Single(logger.Entries).Exception);
            Assert.Equal(0, database.Created);
        }

        #endregion

        #region Session

        [Theory]
        [MemberData(nameof(OperationNames))]
        public async Task Every_command_of_a_transaction_session_carries_its_transaction(string operation)
        {
            var database = NewDatabase(ParcelRows(1));
            await using var session = await database.BeginTransaction(cancellationToken: Token);
            var id = 1;

            await Run(session.Sql($"SELECT `Id`, `Label` FROM `sales`.`Parcels` WHERE `Id` = {id}"), operation);

            var command = Assert.Single(Assert.Single(database.Connections).Commands);
            Assert.NotNull(session.Transaction);
            Assert.Same(session.Transaction, command.Transaction);
            Assert.Equal(Select + " WHERE `Id` = @p0", command.CommandText);
            Assert.Equal(1, Assert.Single(command.Parameters.Cast<DbParameter>()).Value);
        }

        [Fact]
        public async Task The_operations_of_a_session_return_what_the_server_answered_on_its_one_connection()
        {
            var database = NewDatabase(ParcelRows(2));
            await using var session = await database.OpenSession(Token);
            var statement = session.Sql($"SELECT `Id`, `Label` FROM `sales`.`Parcels`");

            Assert.Equal([1, 2], (await statement.Query<Parcel>(Token)).Select(p => p.Id));
            Assert.Equal(1, (await statement.QuerySingle<Parcel>(Token))!.Id);
            Assert.Equal([1, 2], await Read(statement.QueryStream<Parcel>(Token)));
            Assert.Equal(1, await statement.Execute(Token));

            var connection = Assert.Single(database.Connections);
            Assert.Equal(4, connection.Commands.Count);
            Assert.False(connection.WasDisposed);
        }

        [Theory]
        [MemberData(nameof(OperationNames))]
        public async Task A_use_session_renders_with_the_command_builder_of_its_database_not_of_the_connection(string operation)
        {
            //The connection was opened by another database, whose builder writes its parameters
            //another way. The statement takes the marker of the session's own database.
            var other = new SqlDatabase(new SqlBuilder { ParameterMarker = name => ":" + name });
            var connection = (SessionConnection)await other.CreateConnection();
            connection.Inner.ReaderShape = ParcelRows(1);
            var database = NewDatabase();
            var id = 1;

            await using var session = database.Use(connection);
            await Run(session.Sql($"SELECT `Id`, `Label` FROM `sales`.`Parcels` WHERE `Id` = {id}"), operation);

            Assert.Equal(Select + " WHERE `Id` = @p0", Assert.Single(connection.Commands).CommandText);
            Assert.Equal(ConnectionState.Open, connection.State);
        }

        [Fact]
        public async Task On_a_session_the_trace_shows_the_text_with_its_placeholders_never_the_values()
        {
            var logger = new SessionLogger();
            var database = NewDatabase(ParcelRows(1), new DatabaseOptions { TraceLevel = LogLevel.Information }, logger);
            await using var session = await database.OpenSession(Token);
            var secret = "hidden-value";

            foreach (var operation in new[] { "Query", "QuerySingle", "QueryStream", "Execute" })
                await Run(session.Sql($"SELECT `Id`, `Label` FROM `sales`.`Parcels` WHERE `Label` = {secret}"), operation);

            Assert.Equal(4, logger.Entries.Count);
            Assert.All(logger.Entries, entry =>
            {
                Assert.Contains("`Label` = @p0", entry.Message, StringComparison.Ordinal);
                Assert.DoesNotContain(secret, entry.Message, StringComparison.Ordinal);
            });
        }

        [Theory]
        [MemberData(nameof(OperationNames))]
        public async Task On_a_session_a_failure_is_logged_at_the_exception_level_with_the_text_and_never_the_values(string operation)
        {
            var logger = new SessionLogger();
            var database = NewDatabase(options: new DatabaseOptions { ExceptionLevel = LogLevel.Warning }, logger: logger);
            await using var session = await database.OpenSession(Token);
            database.Connections.Single().Close();
            var secret = "hidden-value";

            var thrown = await Assert.ThrowsAsync<Exceptions.DatabaseException>(() => Run(session.Sql($"SELECT `Id`, `Label` FROM `sales`.`Parcels` WHERE `Label` = {secret}"), operation));

            var entry = Assert.Single(logger.Entries);
            Assert.Equal(LogLevel.Warning, entry.Level);
            Assert.Same(thrown, entry.Exception);
            Assert.Contains("`Label` = @p0", entry.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, entry.Message, StringComparison.Ordinal);
            Assert.Equal(0, database.Connections.Single().OpenCount);
        }

        [Theory]
        [MemberData(nameof(OperationNames))]
        public async Task On_a_session_a_cancelled_operation_is_not_logged_as_a_failure(string operation)
        {
            var logger = new SessionLogger();
            var database = NewDatabase(logger: logger);
            await using var session = await database.OpenSession(Token);
            database.Connections.Single().Close();
            using var cancelled = new CancellationTokenSource();
            await cancelled.CancelAsync();
            var statement = session.Sql($"SELECT `Id`, `Label` FROM `sales`.`Parcels`");

            Task call = operation switch
            {
                "Query" => statement.Query<Parcel>(cancelled.Token),
                "QuerySingle" => statement.QuerySingle<Parcel>(cancelled.Token),
                "QueryStream" => Read(statement.QueryStream<Parcel>(cancelled.Token)),
                _ => statement.Execute(cancelled.Token),
            };
            await Assert.ThrowsAnyAsync<Exception>(() => call);

            Assert.Empty(logger.Entries);
        }

        [Fact]
        public async Task A_stream_renders_its_statement_when_enumerated_and_logs_a_rendering_failure_on_a_session_and_on_a_database()
        {
            //A handler that throws is called while rendering: the call to QueryStream renders nothing,
            //the first read does, and the failure is logged there, as any failure of the stream.
            var logger = new SessionLogger();
            var database = new SqlDatabase(TypeHandlerHarness.SqlServer(b => b.AddTypeHandler(new FailingHandler())), new DatabaseOptions { ExceptionLevel = LogLevel.Warning }, logger);
            await using var session = await database.OpenSession(Token);
            var failing = new Failing();

            var fromSession = session.Sql($"SELECT `Id`, `Label` FROM `sales`.`Parcels` WHERE `Id` = {failing}").QueryStream<Parcel>(Token);
            var fromDatabase = database.Sql($"SELECT `Id`, `Label` FROM `sales`.`Parcels` WHERE `Id` = {failing}").QueryStream<Parcel>(Token);
            Assert.Empty(logger.Entries);

            var thrownBySession = await Assert.ThrowsAsync<InvalidOperationException>(() => Read(fromSession));
            var thrownByDatabase = await Assert.ThrowsAsync<InvalidOperationException>(() => Read(fromDatabase));

            Assert.Equal(FailingHandler.Message, thrownBySession.Message);
            Assert.Collection(logger.Entries,
                entry => Assert.Same(thrownBySession, entry.Exception),
                entry => Assert.Same(thrownByDatabase, entry.Exception));
            Assert.Empty(Assert.Single(database.Connections).Commands);
        }

        [Fact]
        public async Task Sql_on_a_disposed_session_throws_ObjectDisposedException()
        {
            var database = NewDatabase();
            var session = await database.OpenSession(Token);
            await session.DisposeAsync();

            var thrown = Assert.Throws<ObjectDisposedException>(() => session.Sql($"SELECT `Id`, `Label` FROM `sales`.`Parcels`"));

            Assert.Equal(typeof(IDatabaseSession).FullName, thrown.ObjectName);
        }

        [Theory]
        [MemberData(nameof(OperationNames))]
        public async Task A_statement_of_a_session_run_after_the_session_is_disposed_throws_ObjectDisposedException(string operation)
        {
            var database = NewDatabase();
            var session = await database.BeginTransaction(cancellationToken: Token);
            var statement = session.Sql($"SELECT `Id`, `Label` FROM `sales`.`Parcels`");
            await session.DisposeAsync();
            var commands = database.Connections.Single().Commands.Count;

            await Assert.ThrowsAsync<ObjectDisposedException>(() => Run(statement, operation));

            Assert.Equal(commands, database.Connections.Single().Commands.Count);
        }

        [Theory]
        [MemberData(nameof(OperationNames))]
        public async Task A_statement_of_a_use_session_whose_transaction_ended_behind_its_back_fails_with_a_DatabaseException(string operation)
        {
            var database = NewDatabase();
            var connection = new SessionConnection();
            var transaction = (SessionTransaction)await connection.BeginTransactionAsync(Token);
            await using var session = database.Use(connection, transaction);
            await transaction.CommitAsync(Token);

            await Assert.ThrowsAsync<Exceptions.DatabaseException>(() => Run(session.Sql($"SELECT `Id`, `Label` FROM `sales`.`Parcels`"), operation));

            Assert.Empty(connection.Commands);
        }

        #endregion

        #region Default members

        [Fact]
        public void The_default_Sql_of_IDatabase_throws_NotSupportedException_naming_the_type()
        {
            IDatabase database = new SqllessDatabase();

            var thrown = Assert.Throws<NotSupportedException>(() => database.Sql($"SELECT 1"));

            Assert.Contains(nameof(SqllessDatabase), thrown.Message, StringComparison.Ordinal);
            Assert.Contains("IDatabase.Sql", thrown.Message, StringComparison.Ordinal);
        }

        #endregion

        #region Helpers and doubles

        private static SqlDatabase NewDatabase(DataTable? rows = null, DatabaseOptions? options = null, ILogger? logger = null)
            => new(new SqlBuilder(), options, logger) { Rows = rows ?? ParcelRows(0) };

        private static async Task<List<int>> Read(IAsyncEnumerable<Parcel> rows)
        {
            var ids = new List<int>();
            await foreach (var row in rows)
                ids.Add(row.Id);
            return ids;
        }

        private static DataTable ParcelRows(int count)
        {
            var table = new DataTable();
            table.Columns.Add("Id", typeof(int));
            table.Columns.Add("Label", typeof(string));
            for (var i = 1; i <= count; i++)
                table.Rows.Add(i, "p" + i);
            return table;
        }

        private static ICommandBuilder ProviderBuilder(string provider)
        {
            var services = new ServiceCollection();
            const string ConnectionString = "Server=localhost;Database=Test";
            _ = provider switch
            {
                "SqlServer" => services.AddSqlServerDatabase(o => o.ConnectionString = ConnectionString),
                "MySql" => services.AddMySqlDatabase(o => o.ConnectionString = ConnectionString),
                _ => services.AddPostgreSqlDatabase(o => o.ConnectionString = ConnectionString),
            };
            using var built = services.BuildServiceProvider();
            return built.GetRequiredService<ICommandBuilder>();
        }

        /// <summary>The test provider, taking the connections of these tests, with a parameter marker a test may change.</summary>
        private sealed class SqlBuilder : TestProviderCommandBuilder
        {
            public Func<string, string>? ParameterMarker { get; init; }

            public override bool Support(DbConnection connection) => connection is SessionConnection || base.Support(connection);

            public override string FormatParameterName(string name) => ParameterMarker?.Invoke(name) ?? base.FormatParameterName(name);
        }

        /// <summary>A database with a command builder, whose connections answer with <see cref="Rows"/>.</summary>
        private sealed class SqlDatabase(ICommandBuilder commandBuilder, DatabaseOptions? options = null, ILogger? logger = null)
            : BaseDatabase(commandBuilder, options ?? new DatabaseOptions(), logger ?? new SessionLogger())
        {
            public List<SessionConnection> Connections { get; } = [];

            public DataTable Rows { get; init; } = ParcelRows(0);

            public Exception? CreateFailure { get; init; }

            /// <summary>Makes the parameters of the commands, for a test that needs a provider's own declaration.</summary>
            public Func<DbParameter>? ParameterFactory { get; init; }

            public override Task<DbConnection> CreateConnection()
            {
                if (CreateFailure is not null)
                    throw CreateFailure;

                var connection = new SessionConnection();
                connection.Inner.ReaderShape = Rows;
                connection.Inner.ParameterFactory = ParameterFactory;
                Connections.Add(connection);
                return Task.FromResult(Attach(connection));
            }
        }

        /// <summary>A type of the application no provider knows, and no handler serves.</summary>
        private readonly record struct Spot(int X);

        /// <summary>A type whose handler prepares its parameter, for a test to see the column it is given.</summary>
        internal sealed record Sized(string Text);

        internal sealed class SizingHandler : TypeHandler<Sized, string>
        {
            public const int Size = 77;

            public List<Type> Columns { get; } = [];

            public override string ToStored(Sized value) => value.Text;

            public override Sized FromStored(string value) => new(value);

            public override void PrepareParameter(DbParameter parameter, ColumnDescriptor column)
            {
                Columns.Add(column.Property.PropertyType);
                parameter.Size = Size;
            }
        }

        /// <summary>A handler of a built-in type: what it stores must be applied once.</summary>
        internal sealed class ExclaimingHandler : TypeHandler<string, string>
        {
            public override string ToStored(string value) => value + "!";

            public override string FromStored(string value) => value[..^1];
        }

        /// <summary>A type no handler is registered for.</summary>
        internal sealed record Marked(string Text);

        internal sealed class MarkHandler : TypeHandler<Marked, string>
        {
            public override string ToStored(Marked value) => "mark:" + value.Text;

            public override Marked FromStored(string value) => new(value["mark:".Length..]);
        }

        /// <summary>Serves <see cref="Marked"/> by type.</summary>
        internal sealed class MarkMapper(TypeMapper inner) : DelegatingTypeMapper(inner)
        {
            private readonly MarkHandler handler = new();

            public override TypeHandler? GetHandler(ColumnDescriptor column)
                => (Nullable.GetUnderlyingType(column.Property.PropertyType) ?? column.Property.PropertyType) == typeof(Marked) ? handler : base.GetHandler(column);
        }

        /// <summary>Gives every int property the handler of strings.</summary>
        internal sealed class WrongMapper(TypeMapper inner) : DelegatingTypeMapper(inner)
        {
            public override TypeHandler? GetHandler(ColumnDescriptor column)
                => column.Property.PropertyType == typeof(int) ? new ExclaimingHandler() : base.GetHandler(column);
        }

        /// <summary>A type whose handler fails to convert it.</summary>
        internal sealed class Failing;

        internal sealed class FailingHandler : TypeHandler<Failing, string>
        {
            public const string Message = "cannot be stored";

            public override string ToStored(Failing value) => throw new InvalidOperationException(Message);

            public override Failing FromStored(string value) => new();
        }

        /// <summary>A database built without a command builder, on the static configuration.</summary>
        private sealed class LegacyDatabase(ILogger logger) : BaseDatabase(new DatabaseOptions(), logger)
        {
            public int Created { get; private set; }

            public override Task<DbConnection> CreateConnection()
            {
                ++Created;
                return Task.FromResult<DbConnection>(new SessionConnection());
            }
        }

        /// <summary>An implementation of <see cref="IDatabase"/> written before <c>Sql</c> existed.</summary>
        private sealed class SqllessDatabase : IDatabase
        {
            public Task<DbConnection> CreateConnection() => throw new NotSupportedException();
            public Task<int> Execute(string sql, object? param = null) => throw new NotSupportedException();
            public Task<string> NewKey<T>() => throw new NotSupportedException();
            public Task<T> Insert<T>(T t) where T : class => throw new NotSupportedException();
            public Task<T> Update<T>(T t) where T : class => throw new NotSupportedException();
            public Task Update<T, TValue>(T t, string columnName, TValue value) where T : class => throw new NotSupportedException();
            public Task DeleteKey<T>(object key) where T : class => throw new NotSupportedException();
            public Task<string> BuildSelectStatement<T>(string? sqlStatement = null) => throw new NotSupportedException();
            public Task<List<T>> Query<T>() => throw new NotSupportedException();
            public Task<List<T>> Query<T>(string sql, object? param = null) => throw new NotSupportedException();
            public Task<List<T>> Query<T>(object? param) => throw new NotSupportedException();
            public Task<T?> QuerySingle<T>(string sql, object? param = null) => throw new NotSupportedException();
            public Task<T?> QuerySingle<T>(object param) => throw new NotSupportedException();
            public Task<List<T>> QueryKeys<T>(IEnumerable<string> keys) => throw new NotSupportedException();
            public Task<bool> Exists<T>(object param) => throw new NotSupportedException();
        }

        #endregion
    }
}
