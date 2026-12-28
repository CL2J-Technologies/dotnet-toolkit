using System.Data;
using System.Data.Common;
using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;
using cl2j.Database.Domain;
using cl2j.Database.TypeHandlers;
using Microsoft.Data.SqlClient;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     What the filter of a table view binds. The statement is written from the properties of
    ///     the filter, and each value is bound as the column of the table it filters on: its type
    ///     (a <c>varchar</c> key compared as <c>nvarchar</c> turns an index seek into a scan), its
    ///     length, its type handler. A filter property that matches no column is bound as it is.
    ///     The model is the key of <c>QueryKey</c>, which already binds from the column: the same
    ///     value, given as a filter, must be declared the same.
    /// </summary>
    public class TableViewFilterParameterTests
    {
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        private static SingleConnectionDatabase Connect(ICommandBuilder builder)
        {
            var connection = new RecordingDbConnection { ParameterFactory = () => new SqlParameter() };
            return new SingleConnectionDatabase(builder, connection);
        }

        private static string[] Parameters(DbCommand command)
            => [.. command.Parameters.Cast<DbParameter>().Select(p => $"{p.ParameterName} {p.Value?.GetType().Name}:{p.Value} {p.DbType} size={p.Size}")];

        //What an operation bound, for the filter and for the key it names.
        private static async Task<(string[] Filter, string[] Key)> Both(ICommandBuilder builder, Func<IDatabase, Task> filter, Func<IDatabase, Task> key)
        {
            var filtered = Connect(builder);
            var keyed = Connect(builder);

            await filter(filtered);
            await key(keyed);

            return (Parameters(filtered.Commands.Single()), Parameters(keyed.Commands.Single()));
        }

        private static async Task Drain<T>(IAsyncEnumerable<T> rows)
        {
            await foreach (var row in rows)
                Assert.NotNull(row);
        }

        [Fact]
        public async Task A_filter_on_a_varchar_key_binds_as_the_key_does()
        {
            var builder = TypeHandlerHarness.SqlServer();
            var expected = new[] { "Code String:c-1 AnsiString size=8000" };

            var (query, key) = await Both(builder, c => c.Table<Coded>().Query(new { Code = "c-1" }, Token), c => c.Table<Coded>().QueryKey("c-1", Token));
            var (single, _) = await Both(builder, c => c.Table<Coded>().QuerySingle(new { Code = "c-1" }, Token), c => c.Table<Coded>().QueryKey("c-1", Token));
            var (exists, _) = await Both(builder, c => c.Table<Coded>().Exists(new { Code = "c-1" }, Token), c => c.Table<Coded>().QueryKey("c-1", Token));
            var (stream, _) = await Both(builder, c => Drain(c.Table<Coded>().QueryStream(new { Code = "c-1" }, Token)), c => c.Table<Coded>().QueryKey("c-1", Token));

            Assert.Equal(expected, key);
            Assert.Equal(key, query);
            Assert.Equal(key, single);
            Assert.Equal(key, exists);
            Assert.Equal(key, stream);
        }

        [Fact]
        public async Task A_filter_on_a_key_the_schema_declares_as_unicode_binds_as_unicode()
        {
            var builder = TypeHandlerHarness.SqlServer();

            var (filter, key) = await Both(builder, c => c.Table<UnicodeKeyedRow>().Query(new { Slug = "café" }, Token), c => c.Table<UnicodeKeyedRow>().QueryKey("café", Token));

            Assert.Equal(key, filter);
            Assert.DoesNotContain("AnsiString", string.Concat(filter), StringComparison.Ordinal);
        }

        [Fact]
        public async Task A_filter_on_a_handled_column_is_declared_as_the_handler_says()
        {
            var builder = TypeHandlerHarness.SqlServer(b => b.AddTypeHandler(new FilterNoteIdHandler()));

            var (filter, key) = await Both(builder, c => c.Table<FilterNote>().Query(new { Id = "é" }, Token), c => c.Table<FilterNote>().QueryKey("é", Token));

            //The handler declares the column nvarchar: not AnsiString, which would drop what it holds.
            Assert.Equal(["Id String:é String size=4000"], key);
            Assert.Equal(key, filter);
        }

        [Fact]
        public async Task A_filter_on_a_handled_column_gives_the_value_to_the_handler()
        {
            var handler = new FilterNoteIdHandler();
            var builder = TypeHandlerHarness.SqlServer(b => b.AddTypeHandler(handler));
            var database = Connect(builder);

            await database.Table<FilterNote>().Query(new { Id = new DocumentId("d1") }, Token);

            Assert.Equal(["Id String:d1 String size=4000"], Parameters(database.Commands.Single()));
            Assert.Equal(["Id"], handler.Prepared);
        }

        [Fact]
        public async Task A_filter_property_that_matches_no_column_binds_as_it_is()
        {
            var builder = TypeHandlerHarness.SqlServer();
            var database = Connect(builder);

            await database.Table<Coded>().Query(new { Other = "o", Rank = 3 }, Token);

            Assert.Equal(["Other String:o String size=4000", "Rank Int32:3 Int32 size=0"], Parameters(database.Commands.Single()));
        }

        [Fact]
        public async Task A_filter_with_no_property_is_not_bound()
        {
            var database = Connect(TypeHandlerHarness.SqlServer());

            await database.Table<Coded>().Query(new { }, Token);

            Assert.Empty(database.Commands.Single().Parameters);
        }

        [Fact]
        public async Task A_filter_of_a_table_given_another_name_binds_from_its_columns()
        {
            var database = Connect(TypeHandlerHarness.SqlServer());

            await database.Table<Coded>("Archive").Query(new { Code = "c-1" }, Token);

            Assert.Equal(["Code String:c-1 AnsiString size=8000"], Parameters(database.Commands.Single()));
        }

        private static readonly string[] Tagged = ["a", "b"];

        [Fact]
        public async Task A_filter_on_a_JSON_column_is_written_as_text_and_a_null_date_stays_null()
        {
            var database = Connect(TypeHandlerHarness.SqlServer());

            await database.Table<Stamped>().Query(new { Tags = Tagged, At = (DateTimeOffset?)null }, Token);

            //The text of the column, and no date made up where the filter has none.
            Assert.Equal(["Tags String:[\"a\",\"b\"] String size=4000", "At DBNull: DateTimeOffset size=0"], Parameters(database.Commands.Single()));
        }

        //A handler of the key that writes it nvarchar and tells which columns it prepared.
        private sealed class FilterNoteIdHandler : TypeHandler<DocumentId, string>
        {
            public List<string> Prepared { get; } = [];

            public override string ToStored(DocumentId value) => value.Value;

            public override DocumentId FromStored(string value) => new(value);

            public override string? GetColumnType(ColumnDescriptor column) => "nvarchar(40)";

            public override void PrepareParameter(DbParameter parameter, ColumnDescriptor column) => Prepared.Add(column.Name);
        }

        [Table("FilterNotes")]
        private sealed class FilterNote
        {
            [Column(IsKey = true)]
            public DocumentId Id { get; set; }

            [Column(Length = 40)]
            public string? Title { get; set; }
        }

        [Table("Stamped")]
        private sealed class Stamped
        {
            [Column(IsKey = true)]
            public int Id { get; set; }

            [Column(Json = true)]
            public string[] Tags { get; set; } = [];

            public DateTimeOffset At { get; set; }
        }

        //A varchar key whose name is not Id: nothing about the filter says it is a key.
        [Table("Coded")]
        private sealed class Coded
        {
            [Column(Name = "Code", IsKey = true, Length = 20)]
            public string Code { get; set; } = string.Empty;

            [Column(Name = "Label", Length = 50)]
            public string? Label { get; set; }
        }
    }
}
