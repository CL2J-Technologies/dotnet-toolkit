using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     <see cref="AnsiString"/> on a server: a raw-SQL parameter sent as an ANSI string, in the
    ///     anonymous object of <c>Query</c>, <c>QuerySingle</c> and <c>Execute</c>, in a hole of
    ///     <c>Sql(...)</c>, and in a session. What it changes on SQL Server (an index seek instead of a
    ///     scan) is proved by the plan tests; here the value must arrive whole, on every provider.
    ///     PostgreSQL and MySQL have no ANSI string parameter and send it as text.
    /// </summary>
    public abstract class AnsiParameterTestsBase(IDatabaseFixture fixture) : IAsyncLifetime
    {
        private ServiceProvider provider = null!;
        private IDatabase database = null!;

        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        public async ValueTask InitializeAsync()
        {
            var services = new ServiceCollection();
            fixture.AddDatabase(services, null, o => o.ConnectionString = fixture.ConnectionString);
            provider = services.BuildServiceProvider();
            database = provider.GetRequiredService<IDatabase>();

            await database.Table<AnsiRow>().DropTableIfExists(Cancel);
            await database.Table<AnsiRow>().CreateTable(Cancel);
            await database.Table<AnsiWideRow>().DropTableIfExists(Cancel);
            await database.Table<AnsiWideRow>().CreateTable(Cancel);
            await database.Table<AnsiRow>().BulkInsert(
            [
                new AnsiRow { Id = "code-a", Label = "apple" },
                new AnsiRow { Id = "code-b", Label = "banana" },
                new AnsiRow { Id = "code-c", Label = null },
            ], Cancel);
        }

        public async ValueTask DisposeAsync()
        {
            await database.Table<AnsiRow>().DropTableIfExists(CancellationToken.None);
            await database.Table<AnsiWideRow>().DropTableIfExists(CancellationToken.None);
            await provider.DisposeAsync();
            GC.SuppressFinalize(this);
        }

        private async Task<AnsiRow?> Read(string id) => await database.Table<AnsiRow>().QueryKey(id, Cancel);

        [Fact]
        public async Task An_AnsiString_in_a_parameter_object_selects_the_row_it_names()
        {
            var rows = await database.Query<AnsiRow>("SELECT id, label FROM ansi_rows WHERE id = @id", new { id = new AnsiString("code-b") });
            var row = await database.QuerySingle<AnsiRow>("SELECT id, label FROM ansi_rows WHERE id = @id", new { id = new AnsiString("code-a", 20) });

            Assert.Equal("banana", Assert.Single(rows).Label);
            Assert.Equal("apple", row!.Label);
        }

        [Fact]
        public async Task An_AnsiString_in_a_parameter_object_is_written_whole()
        {
            var longText = new string('x', 100);

            var inserted = await database.Execute("INSERT INTO ansi_rows (id, label) VALUES (@id, @label)", new { id = new AnsiString("code-d"), label = new AnsiString(longText) });

            Assert.Equal(1, inserted);
            Assert.Equal(longText, (await Read("code-d"))!.Label);
        }

        [Fact]
        public async Task An_AnsiString_in_a_parameter_object_streams_the_row_it_names()
        {
            var rows = new List<AnsiRow>();
            await foreach (var row in database.QueryStream<AnsiRow>("SELECT id, label FROM ansi_rows WHERE id = @id", new { id = new AnsiString("code-b") }, Cancel))
                rows.Add(row);

            Assert.Equal("banana", Assert.Single(rows).Label);
        }

        [Fact]
        public async Task A_null_AnsiString_is_written_as_a_database_null()
        {
            var inserted = await database.Execute("INSERT INTO ansi_rows (id, label) VALUES (@id, @label)", new { id = new AnsiString("code-e"), label = new AnsiString(null) });
            var updated = await database.Execute("UPDATE ansi_rows SET label = @label WHERE id = @id", new { id = new AnsiString("code-a"), label = (AnsiString?)null });

            Assert.Equal(1, inserted);
            Assert.Equal(1, updated);
            Assert.Null((await Read("code-e"))!.Label);
            Assert.Null((await Read("code-a"))!.Label);
        }

        [Fact]
        public async Task A_Length_shorter_than_the_value_is_refused_and_nothing_is_written()
        {
            var thrown = await Assert.ThrowsAsync<ArgumentException>(() => database.Execute("INSERT INTO ansi_rows (id, label) VALUES (@id, @label)", new { id = new AnsiString("code-f"), label = new AnsiString("abcdef", 3) }));

            Assert.Contains("label", thrown.Message, StringComparison.Ordinal);
            Assert.Null(await Read("code-f"));
        }

        [Fact]
        public async Task An_empty_AnsiString_is_written_as_an_empty_text_and_not_as_a_null()
        {
            var inserted = await database.Execute("INSERT INTO ansi_rows (id, label) VALUES (@id, @label)", new { id = new AnsiString("code-k"), label = new AnsiString("") });
            var selected = await database.Query<AnsiRow>("SELECT id, label FROM ansi_rows WHERE label = @label", new { label = new AnsiString("") }, Cancel);

            Assert.Equal(1, inserted);
            Assert.Equal("", (await Read("code-k"))!.Label);
            Assert.Equal("code-k", Assert.Single(selected).Id);
        }

        [Theory]
        [InlineData(8001, 8001)]
        [InlineData(9000, 8500)]
        [InlineData(9000, 10)]
        [InlineData(20000, 8500)]
        public async Task A_Length_above_8000_that_holds_the_value_is_accepted_and_the_value_written_whole(int length, int textLength)
        {
            //Past what a varchar that is not max can be: the declaration is the provider's to make of it,
            //and no character may be lost.
            var text = string.Concat(Enumerable.Range(0, textLength).Select(i => (char)('a' + (i % 26))));

            await database.Execute("INSERT INTO ansi_wide_rows (id, body) VALUES (@id, @body)", new { id = new AnsiString("wide"), body = new AnsiString(text, length) });

            var row = await database.Table<AnsiWideRow>().QueryKey("wide", Cancel);
            Assert.Equal(text, row!.Body);
        }

        [Fact]
        public async Task An_AnsiString_hole_of_Sql_selects_and_writes_its_value()
        {
            var id = new AnsiString("code-g");
            var label = new AnsiString("grape", 10);

            var inserted = await database.Sql($"INSERT INTO ansi_rows (id, label) VALUES ({id}, {label})").Execute(Cancel);
            var row = await database.Sql($"SELECT id, label FROM ansi_rows WHERE id = {id}").QuerySingle<AnsiRow>(Cancel);

            Assert.Equal(1, inserted);
            Assert.Equal("grape", row!.Label);
        }

        [Fact]
        public async Task An_optional_AnsiString_filter_reads_every_row_when_null_and_filters_when_set()
        {
            AnsiString? none = null;
            AnsiString? banana = new AnsiString("code-b");

            var all = await database.Sql($"SELECT id, label FROM ansi_rows WHERE ({none} IS NULL OR id = {none})").Query<AnsiRow>(Cancel);
            var filtered = await database.Sql($"SELECT id, label FROM ansi_rows WHERE ({banana} IS NULL OR id = {banana})").Query<AnsiRow>(Cancel);

            Assert.Equal(3, all.Count);
            Assert.Equal("banana", Assert.Single(filtered).Label);
        }

        [Fact]
        public async Task An_AnsiString_hole_with_a_Length_shorter_than_the_value_is_refused()
        {
            var label = new AnsiString("abcdef", 3);

            var thrown = await Assert.ThrowsAsync<ArgumentException>(() => database.Sql($"INSERT INTO ansi_rows (id, label) VALUES ({"code-h"}, {label})").Execute(Cancel));

            //The refusal of the length, not the provider's own failure to bind an unknown type.
            Assert.Contains("Length", thrown.Message, StringComparison.Ordinal);
            Assert.Null(await Read("code-h"));
        }

        [Fact]
        public async Task An_AnsiString_in_a_session_runs_in_its_transaction()
        {
            var id = new AnsiString("code-i");

            await using (var session = await database.BeginTransaction(cancellationToken: Cancel))
            {
                await session.Sql($"INSERT INTO ansi_rows (id, label) VALUES ({id}, {new AnsiString("kept")})").Execute(Cancel);
                await session.Execute("UPDATE ansi_rows SET label = @label WHERE id = @id", new { id, label = new AnsiString("renamed") }, Cancel);

                var inside = await session.QuerySingle<AnsiRow>("SELECT id, label FROM ansi_rows WHERE id = @id", new { id }, Cancel);
                Assert.Equal("renamed", inside!.Label);

                await session.Commit(Cancel);
            }

            Assert.Equal("renamed", (await Read("code-i"))!.Label);
        }

        [Fact]
        public async Task An_AnsiString_written_in_a_session_that_is_not_committed_is_gone()
        {
            await using (var session = await database.BeginTransaction(cancellationToken: Cancel))
            {
                await session.Execute("INSERT INTO ansi_rows (id, label) VALUES (@id, @label)", new { id = new AnsiString("code-j"), label = new AnsiString("pending") }, Cancel);
            }

            Assert.Null(await Read("code-j"));
        }
    }

    //No length: the longest text the provider has, which holds what a Length above 8000 declares.
    [Table("ansi_wide_rows")]
    public sealed class AnsiWideRow
    {
        [Column(Name = "id", IsKey = true, Length = 20)]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "body")]
        public string? Body { get; set; }
    }

    [Table("ansi_rows")]
    public sealed class AnsiRow
    {
        [Column(Name = "id", IsKey = true, Length = 20)]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "label", Length = 100)]
        public string? Label { get; set; }
    }
}
