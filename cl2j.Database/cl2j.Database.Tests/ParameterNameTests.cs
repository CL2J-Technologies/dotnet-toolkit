using System.Data.Common;
using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Descriptors;
using cl2j.Tooling.Exceptions;
using Microsoft.Data.SqlClient;
using MySqlConnector;
using Npgsql;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     A parameter name is valid whatever the column name holds, and a name that was already
    ///     valid is not touched. See issue #170.
    /// </summary>
    public class ParameterNameTests
    {
        public const string SqlServer = "SqlServer";
        public const string MySql = "MySql";
        public const string PostgreSql = "PostgreSql";

        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        private static ICommandBuilder Builder(string provider)
        {
#pragma warning disable CS0618 // The static registry gives a builder without a server.
            cl2j.Database.SqlServer.SqlServer.Register();
            cl2j.Database.MySql.MySql.Register();
            cl2j.Database.PostgreSql.PostgreSql.Register();
#pragma warning restore CS0618
            using DbConnection connection = provider switch
            {
                SqlServer => new SqlConnection(),
                MySql => new MySqlConnection(),
                _ => new NpgsqlConnection()
            };
            return CommandBuilderFactory.GetCommandBuilder(connection);
        }

        private static async Task<List<RecordingDbCommand>> Run(ICommandBuilder builder, Func<DbConnection, Task> operation)
        {
            var database = new RecordingDatabase(builder) { Configure = c => c.ScalarResult = 1 };
            var connection = database.Open();
            await operation(connection);
            return connection.Commands;
        }

        private static List<string> Bound(DbCommand command)
            => [.. command.Parameters.Cast<DbParameter>().Select(p => $"{p.ParameterName}={p.Value}")];

        private static Ordinary NewOrdinary() => new() { Code = "c", Plain = "p", Snake = "s", Accented = "a", Greek = "g", Han = "h", Digit = "d", Under = "u" };

        [Theory]
        [InlineData(SqlServer, "[", "]")]
        [InlineData(MySql, "`", "`")]
        [InlineData(PostgreSql, "\"", "\"")]
        public async Task The_statements_and_parameters_of_an_ordinary_entity_are_what_they_were(string provider, string open, string close)
        {
            var builder = Builder(provider);
            string Q(string sql) => sql.Replace("[", open, StringComparison.Ordinal).Replace("]", close, StringComparison.Ordinal);

            Assert.Equal(Q("INSERT INTO [Ordinary] ([Code],[Plain],[snake_case_2],[Café],[Ελληνικά],[名前],[1x],[_x]) VALUES (@Code,@Plain,@snake_case_2,@Café,@Ελληνικά,@名前,@1x,@_x)"),
                builder.GetInsertStatement(typeof(Ordinary)).Text);
            Assert.Equal(Q("UPDATE [Ordinary] SET [Plain]=@Plain, [snake_case_2]=@snake_case_2, [Café]=@Café, [Ελληνικά]=@Ελληνικά, [名前]=@名前, [1x]=@1x, [_x]=@_x WHERE [Code]=@Code"),
                builder.GetUpdateStatement(typeof(Ordinary)).Text);
            Assert.Equal(Q("UPDATE [Ordinary] SET [Café]=@Café WHERE [Code]=@Code"), builder.GetUpdateColumnStatement(typeof(Ordinary), "Café").Text);
            Assert.Equal(Q("DELETE FROM [Ordinary] WHERE [Code]=@Code"), builder.GetDeleteStatement(typeof(Ordinary)).Text);
            Assert.EndsWith(Q(" WHERE [Code]=@Code"), builder.GetQueryByKeyStatement(typeof(Ordinary)).Text, StringComparison.Ordinal);
            Assert.EndsWith(Q(" WHERE [Plain]=@Plain AND [Id]=@Id"), builder.GetQueryStatement(typeof(Ordinary), new { Plain = "p", Id = 1 }.GetType()).Text, StringComparison.Ordinal);

            var commands = await Run(builder, c => c.Insert(NewOrdinary(), Cancel));

            Assert.Equal(["Code=c", "Plain=p", "snake_case_2=s", "Café=a", "Ελληνικά=g", "名前=h", "1x=d", "_x=u"], Bound(commands[0]));
        }

        //What each driver reads as a parameter name, as swept against a server of each.
        [Theory]
        [InlineData(SqlServer, "a$")]
        [InlineData(SqlServer, "$")]
        [InlineData(SqlServer, "#a")]
        [InlineData(SqlServer, "a@")]
        [InlineData(SqlServer, "a\u0301")]
        [InlineData(SqlServer, "a＿")]
        [InlineData(MySql, "a$")]
        [InlineData(MySql, "a.b")]
        [InlineData(MySql, "a€b")]
        [InlineData(MySql, "a\u00A0b")]
        [InlineData(MySql, "a😀")]
        [InlineData(PostgreSql, "a.b")]
        [InlineData(PostgreSql, ".a")]
        public void A_name_the_driver_reads_is_kept_as_it_is(string provider, string name)
            => Assert.Equal("@" + name, Single(Builder(provider), name));

        [Theory]
        [InlineData(SqlServer, "a]b")]
        [InlineData(SqlServer, "a b")]
        [InlineData(SqlServer, "a.b")]
        [InlineData(SqlServer, "@ab")]
        [InlineData(SqlServer, "a😀")]
        [InlineData(SqlServer, "aȡ")]
        [InlineData(SqlServer, "a€b")]
        [InlineData(MySql, "a]b")]
        [InlineData(MySql, "a b")]
        [InlineData(MySql, "a#")]
        [InlineData(MySql, "@ab")]
        [InlineData(MySql, "\u00A0ab")]
        [InlineData(PostgreSql, "a]b")]
        [InlineData(PostgreSql, "a$")]
        [InlineData(PostgreSql, "#a")]
        [InlineData(PostgreSql, "e\u0301")]
        [InlineData(PostgreSql, "a😀")]
        public void A_name_the_driver_does_not_read_is_replaced(string provider, string name)
            => Assert.Matches("^@[A-Za-z0-9_]+$", Single(Builder(provider), name));

        //The parameter a filter with one column of this name is written with.
        private static string Single(ICommandBuilder builder, string name)
        {
            var type = NamedColumn.Type(name);
            var text = builder.GetQueryStatement(typeof(Ordinary), type).Text;
            return text[(text.LastIndexOf('=') + 1)..];
        }

        [Theory]
        [InlineData(SqlServer, "[Colliding] ([Code],[a]]b],[a b],[a_b]) VALUES (@Code,@a_b_2,@a_b_3,@a_b)")]
        [InlineData(MySql, "`Colliding` (`Code`,`a]b`,`a b`,`a_b`) VALUES (@Code,@a_b_2,@a_b_3,@a_b)")]
        [InlineData(PostgreSql, "\"Colliding\" (\"Code\",\"a]b\",\"a b\",\"a_b\") VALUES (@Code,@a_b_2,@a_b_3,@a_b)")]
        public async Task Two_columns_never_share_a_parameter(string provider, string insert)
        {
            var builder = Builder(provider);

            Assert.Equal("INSERT INTO " + insert, builder.GetInsertStatement(typeof(Colliding)).Text);

            var commands = await Run(builder, c => c.Insert(new Colliding { Code = "c", Bracket = "1", Space = "2", Underscore = "3" }, Cancel));
            Assert.Equal(["Code=c", "a_b_2=1", "a_b_3=2", "a_b=3"], Bound(commands[0]));
        }

        //All three drivers compare parameter names without case.
        [Theory]
        [InlineData(SqlServer)]
        [InlineData(MySql)]
        [InlineData(PostgreSql)]
        public async Task Columns_that_differ_by_case_get_parameters_that_differ(string provider)
        {
            var commands = await Run(Builder(provider), c => c.Insert(new Cased { Code = "c", Lower = "1", Upper = "2", Suffixed = "3" }, Cancel));

            Assert.Equal(["Code=c", "ab=1", "AB_3=2", "ab_2=3"], Bound(commands[0]));
        }

        //The SQL Server collation also ignores width, which a replaced name must not run into.
        [Fact]
        public void A_replaced_name_stays_clear_of_what_SQL_Server_takes_for_the_same()
        {
            var text = Builder(SqlServer).GetInsertStatement(typeof(Wide)).Text;

            Assert.EndsWith("VALUES (@Code,@a_b_2,@a＿b)", text, StringComparison.Ordinal);
        }

        //Names the SQL Server collation takes for one, as a server answered when two parameters were
        //declared under them.
        [Theory]
        [InlineData("\u03C3", "\u03C2")]
        [InlineData("\u00E9", "e\u0301")]
        [InlineData("a", "a\u200D")]
        [InlineData("\u304B", "\u30AB")]
        [InlineData("a1", "a\uFF11")]
        public void Columns_SQL_Server_takes_for_one_get_parameters_it_does_not(string first, string second)
        {
            var text = Builder(SqlServer).GetInsertStatement(NamedColumn.Type(first, second)).Text;

            //The second name is replaced, each character that is not plain becoming an underscore.
            var replaced = string.Concat(second.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_'));
            Assert.EndsWith($"VALUES (@{first},@{replaced})", text, StringComparison.Ordinal);
        }

        [Fact]
        public void A_name_too_long_for_SQL_Server_is_shortened_and_stays_distinct()
        {
            var text = Builder(SqlServer).GetInsertStatement(typeof(Long)).Text;
            var names = text[(text.LastIndexOf('(') + 1)..^1].Split(',');

            Assert.Equal(3, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            //The @ counts toward the 128 characters SqlClient allows.
            Assert.All(names, n => Assert.True(n.Length <= 128, n));
        }

        [Fact]
        public void The_generated_names_of_a_key_list_are_not_given_to_a_column()
        {
            var builder = new TestProviderCommandBuilder();

            Assert.EndsWith("VALUES (@Code,@key0,@KEY0_2,@key_0)", builder.GetInsertStatement(typeof(KeyNamed)).Text, StringComparison.Ordinal);
        }

        [Fact]
        public void Every_description_of_a_type_gives_the_same_names()
        {
            Assert.Equal(new TestProviderCommandBuilder().GetInsertStatement(typeof(Colliding)).Text,
                new TestProviderCommandBuilder().GetInsertStatement(typeof(Colliding)).Text);
        }

        //A provider that says nothing about its names replaces only what none of the three drivers reads.
        [Theory]
        [InlineData("a$", true)]
        [InlineData("a.b", true)]
        [InlineData("#a", true)]
        [InlineData("a@", true)]
        [InlineData("a€b", true)]
        [InlineData("a b", false)]
        [InlineData("a]b", false)]
        [InlineData("a\"b", false)]
        [InlineData("a'b", false)]
        [InlineData("a;b", false)]
        [InlineData("a-b", false)]
        [InlineData("@a", false)]
        [InlineData("a\u00A0", true)]
        [InlineData("\u00A0a", false)]
        public void A_provider_of_its_own_keeps_any_name_a_known_driver_reads(string name, bool kept)
        {
            var parameter = Single(new TestProviderCommandBuilder(), name);

            if (kept)
                Assert.Equal("@" + name, parameter);
            else
                Assert.Matches("^@[A-Za-z0-9_]+$", parameter);
        }

        public static TheoryData<string> FilterOperations => [.. Filtered.Keys];

        private static readonly Dictionary<string, Func<DbConnection, object, CancellationToken, Task>> Filtered = new()
        {
            ["Query"] = (c, f, t) => c.Query<Colliding>(f, t),
            ["QueryStream"] = (c, f, t) => Drain(c.QueryStream<Colliding>(f, t)),
            ["QuerySingle"] = (c, f, t) => c.QuerySingle<Colliding>(f, t),
            ["View.Query"] = (c, f, t) => c.Table<Colliding>("Other").Query(f, t),
            ["View.QueryStream"] = (c, f, t) => Drain(c.Table<Colliding>("Other").QueryStream(f, t)),
            ["View.QuerySingle"] = (c, f, t) => c.Table<Colliding>("Other").QuerySingle(f, t),
            ["View.Exists"] = (c, f, t) => c.Table<Colliding>("Other").Exists(f, t),
        };

        private static async Task Drain<T>(IAsyncEnumerable<T> rows)
        {
            await foreach (var _ in rows)
            {
            }
        }

        [Theory]
        [MemberData(nameof(FilterOperations))]
        public async Task A_filter_binds_the_names_its_statement_uses(string operation)
        {
            var filter = new CasedFilter { Space = "1", Lower = "2", Upper = "3" };

            var commands = await Run(new TestProviderCommandBuilder(), c => Filtered[operation](c, filter, Cancel));

            Assert.EndsWith("WHERE `a b`=@a_b AND `ab`=@ab AND `AB`=@AB_2", commands[0].CommandText, StringComparison.Ordinal);
            Assert.Equal(["a_b=1", "ab=2", "AB_2=3"], Bound(commands[0]));
        }

        //Raw SQL is the caller's, who wrote the names of the properties in it.
        [Fact]
        public async Task A_parameter_object_of_raw_SQL_keeps_its_names()
        {
            var filter = new CasedFilter { Space = "1", Lower = "2", Upper = "3" };

            var commands = await Run(new TestProviderCommandBuilder(), async c =>
            {
                await c.Execute("SELECT @ab, @AB", filter, Cancel);
                await c.Query<Colliding>("SELECT @ab, @AB", filter, Cancel);
                await c.QuerySingle<Colliding>("SELECT @ab, @AB", filter, Cancel);
                await Drain(c.QueryStream<Colliding>("SELECT @ab, @AB", filter, Cancel));
                await c.Execute("SELECT @Plain", new { Plain = "p", snake_case = 1 }, Cancel);
            });

            //A name no statement could hold is bound under the replaced one, so that it does not
            //break the command.
            Assert.All(commands.Take(4), command => Assert.Equal(["a_b=1", "ab=2", "AB=3"], Bound(command)));
            Assert.Equal(["Plain=p", "snake_case=1"], Bound(commands[4]));
        }

        [Theory]
        [InlineData("Label", "Label")]
        [InlineData("label", "label_2")]
        public async Task UpdateColumn_binds_the_column_its_statement_sets(string column, string parameter)
        {
            var item = new Twins { Code = "c", First = "first", Second = "second" };

            var commands = await Run(new TestProviderCommandBuilder(), c => c.UpdateColumn(item, column, "new", Cancel));

            Assert.Equal($"UPDATE `Twins` SET `{column}`=@{parameter} WHERE `Code`=@Code", commands[0].CommandText);
            Assert.Equal([$"{parameter}=new", "Code=c"], Bound(commands[0]));
        }

        //A provider that finds the column of UpdateColumn more loosely than the library does is
        //refused rather than given the value of another column.
        [Fact]
        public async Task UpdateColumn_finds_its_value_column_by_its_exact_name()
        {
            var item = new Twins { Code = "c", First = "first", Second = "second" };

            await Assert.ThrowsAsync<ValidationException>(() => Run(new AnyCase(), c => c.UpdateColumn(item, "LABEL", "new", Cancel)));
        }

        private sealed class AnyCase : TestProviderCommandBuilder
        {
            public override TextStatement GetUpdateColumnStatement(Type type, string columnName)
                => base.GetUpdateColumnStatement(type, "Label");
        }

        [Fact]
        public void A_column_described_by_hand_is_bound_under_its_name()
            => Assert.Equal("a b", new ColumnDescriptor { Name = "a b" }.ParameterName);

        //A formatter that is not built on RelationalCommandBuilder has no rule of its own to give.
        [Fact]
        public void A_formatter_of_its_own_gets_the_default_rule()
        {
            var table = TableDescriptorFactory.Create(typeof(Colliding), new PlainFormatter());

            Assert.Equal(["Code", "a_b_2", "a_b_3", "a_b"], table.Columns.Select(c => c.ParameterName));
        }

        private sealed class PlainFormatter : IDatabaseFormatter
        {
            public string FormatTableName(string table, string? schema = null) => table;

            public string FormatColumnName(string name) => name;

            public string FormatParameterName(string name) => "@" + name;

            public string GetColumnDataType(ColumnDescriptor column) => "text";

            public string GetColumnKeyType(ColumnDescriptor column) => " NOT NULL";
        }

        [Fact]
        public async Task A_provider_that_writes_its_own_markers_is_given_the_names_that_are_bound()
        {
            var builder = new ColonMarkers();
            var item = new Colliding { Code = "c", Bracket = "1", Space = "2", Underscore = "3" };

            var commands = await Run(builder, async c =>
            {
                await c.Insert(item, Cancel);
                await c.Update(item, Cancel);
                await c.UpdateColumn(item, "a b", "x", Cancel);
                await c.Delete(item, Cancel);
                await c.DeleteKey<Colliding>("c", Cancel);
                await c.QueryKey<Colliding>("c", Cancel);
                await c.QueryKeys<Colliding>(["c"], Cancel);
                await c.Query<Colliding>(new CasedFilter { Space = "1" }, Cancel);
            });

            Assert.All(commands, command => Assert.All(command.Parameters.Cast<DbParameter>(),
                p => Assert.Contains(":" + p.ParameterName, command.CommandText, StringComparison.Ordinal)));
        }

        private sealed class ColonMarkers : TestProviderCommandBuilder
        {
            public override string FormatParameterName(string name) => ":" + name;
        }

        [Table("Ordinary")]
        private sealed class Ordinary
        {
            [Column(Key = KeyType.Key)]
            public string Code { get; set; } = string.Empty;

            public string Plain { get; set; } = string.Empty;

            [Column(Name = "snake_case_2")]
            public string Snake { get; set; } = string.Empty;

            [Column(Name = "Café")]
            public string Accented { get; set; } = string.Empty;

            [Column(Name = "Ελληνικά")]
            public string Greek { get; set; } = string.Empty;

            [Column(Name = "名前")]
            public string Han { get; set; } = string.Empty;

            [Column(Name = "1x")]
            public string Digit { get; set; } = string.Empty;

            [Column(Name = "_x")]
            public string Under { get; set; } = string.Empty;
        }

        [Table("Colliding")]
        private sealed class Colliding
        {
            [Column(Key = KeyType.Key)]
            public string Code { get; set; } = string.Empty;

            [Column(Name = "a]b")]
            public string Bracket { get; set; } = string.Empty;

            [Column(Name = "a b")]
            public string Space { get; set; } = string.Empty;

            [Column(Name = "a_b")]
            public string Underscore { get; set; } = string.Empty;
        }

        [Table("Cased")]
        private sealed class Cased
        {
            [Column(Key = KeyType.Key)]
            public string Code { get; set; } = string.Empty;

            [Column(Name = "ab")]
            public string Lower { get; set; } = string.Empty;

            [Column(Name = "AB")]
            public string Upper { get; set; } = string.Empty;

            [Column(Name = "ab_2")]
            public string Suffixed { get; set; } = string.Empty;
        }

        private sealed class CasedFilter
        {
            [Column(Name = "a b")]
            public string Space { get; set; } = string.Empty;

            [Column(Name = "ab")]
            public string Lower { get; set; } = string.Empty;

            [Column(Name = "AB")]
            public string Upper { get; set; } = string.Empty;
        }

        [Table("Wide")]
        private sealed class Wide
        {
            [Column(Key = KeyType.Key)]
            public string Code { get; set; } = string.Empty;

            [Column(Name = "a b")]
            public string Space { get; set; } = string.Empty;

            [Column(Name = "a＿b")]
            public string Fullwidth { get; set; } = string.Empty;
        }

        [Table("Long")]
        private sealed class Long
        {
            private const string Start = "abcdefghij_abcdefghij_abcdefghij_abcdefghij_abcdefghij_abcdefghij_abcdefghij_abcdefghij_abcdefghij_abcdefghij_abcdefghij_abcdef";

            [Column(Key = KeyType.Key)]
            public string Code { get; set; } = string.Empty;

            [Column(Name = Start + "1")]
            public string First { get; set; } = string.Empty;

            [Column(Name = Start + "2")]
            public string Second { get; set; } = string.Empty;
        }

        [Table("KeyNamed")]
        private sealed class KeyNamed
        {
            [Column(Key = KeyType.Key)]
            public string Code { get; set; } = string.Empty;

            [Column(Name = "key0")]
            public string Lower { get; set; } = string.Empty;

            [Column(Name = "KEY0")]
            public string Upper { get; set; } = string.Empty;

            [Column(Name = "key 0")]
            public string Spaced { get; set; } = string.Empty;
        }

        [Table("Twins")]
        private sealed class Twins
        {
            [Column(Key = KeyType.Key)]
            public string Code { get; set; } = string.Empty;

            [Column(Name = "Label")]
            public string First { get; set; } = string.Empty;

            [Column(Name = "label")]
            public string Second { get; set; } = string.Empty;
        }
    }
}
