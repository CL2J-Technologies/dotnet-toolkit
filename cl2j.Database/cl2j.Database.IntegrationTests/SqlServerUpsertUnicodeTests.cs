using cl2j.Database.DataAnnotations;
using cl2j.Database.Keys;
using Microsoft.Data.SqlClient;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    /// What <c>Upsert</c> and <c>InsertIfNotExists</c> do on SQL Server with a string that a <c>varchar</c> column
    /// cannot hold, against the same calls on an <c>nvarchar</c> column.
    /// </summary>
    [Collection(SqlServerCollection.Name)]
    public class SqlServerUpsertUnicodeTests(SqlServerFixture fixture) : IAsyncLifetime
    {
        //U+0101 is not in the default code page: a varchar column stores the letter without its macron
        private const string Outside = "\u0101dmin";

        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        private Databases.IDatabase Database => fixture.Database;

        public async ValueTask InitializeAsync()
        {
            await Drop();
            await Database.Table<UpsNamed>().CreateTable(Cancel);
            await Database.Table<UpsCoded>().CreateTable(Cancel);
            await Database.Table<UpsTwin>().CreateTable(Cancel);
            await Database.Table<UpsUnicodeNamed>().CreateTable(Cancel);
            await Database.Table<UpsUnicodeCoded>().CreateTable(Cancel);
            await Database.Execute("CREATE UNIQUE INDEX [ux_UpsCoded_Code] ON [UpsCoded] ([Code])", cancellationToken: Cancel);
            await Database.Execute("CREATE UNIQUE INDEX [ux_UpsUnicodeCodes_Code] ON [UpsUnicodeCodes] ([Code])", cancellationToken: Cancel);
        }

        public async ValueTask DisposeAsync()
        {
            await Drop();
            GC.SuppressFinalize(this);
        }

        private async Task Drop()
        {
            await Database.Table<UpsNamed>().DropTableIfExists(CancellationToken.None);
            await Database.Table<UpsCoded>().DropTableIfExists(CancellationToken.None);
            await Database.Table<UpsTwin>().DropTableIfExists(CancellationToken.None);
            await Database.Table<UpsUnicodeNamed>().DropTableIfExists(CancellationToken.None);
            await Database.Table<UpsUnicodeCoded>().DropTableIfExists(CancellationToken.None);
        }

        [Fact]
        public async Task A_varchar_key_stores_another_value_which_the_value_given_no_longer_finds()
        {
            var table = Database.Table<UpsNamed>();

            await table.Upsert(new UpsNamed { Id = Outside, Label = "first" }, cancellationToken: Cancel);

            Assert.Equal("admin", Assert.Single(await table.Query(Cancel)).Id);
            Assert.Null(await table.QueryKey(Outside, Cancel));

            await AssertDuplicateKey(() => table.Upsert(new UpsNamed { Id = Outside, Label = "second" }, cancellationToken: Cancel));
            await AssertDuplicateKey(() => table.InsertIfNotExists(new UpsNamed { Id = Outside, Label = "second" }, Cancel));

            Assert.Equal("first", Assert.Single(await table.Query(Cancel)).Label);
        }

        [Fact]
        public async Task A_varchar_match_column_with_a_unique_index_refuses_the_second_call()
        {
            var table = Database.Table<UpsCoded>();

            await table.Upsert(new UpsCoded { Code = Outside, Label = "first" }, x => x.Code, cancellationToken: Cancel);

            Assert.Equal("admin", Assert.Single(await table.Query(Cancel)).Code);

            await AssertDuplicateKey(() => table.Upsert(new UpsCoded { Code = Outside, Label = "second" }, x => x.Code, cancellationToken: Cancel));
            await AssertDuplicateKey(() => table.InsertIfNotExists(new UpsCoded { Code = Outside, Label = "second" }, x => x.Code, Cancel));

            Assert.Equal("first", Assert.Single(await table.Query(Cancel)).Label);
        }

        [Fact]
        public async Task A_varchar_match_column_without_a_unique_index_adds_a_row_at_each_call()
        {
            var table = Database.Table<UpsTwin>();

            await table.Upsert(new UpsTwin { Code = Outside, Label = "first" }, x => x.Code, cancellationToken: Cancel);
            await table.Upsert(new UpsTwin { Code = Outside, Label = "second" }, x => x.Code, cancellationToken: Cancel);
            var added = await table.InsertIfNotExists(new UpsTwin { Code = Outside, Label = "third" }, x => x.Code, Cancel);

            Assert.True(added);
            var rows = (await table.Query(Cancel)).OrderBy(r => r.Id).ToList();
            Assert.Equal(["admin", "admin", "admin"], rows.Select(r => r.Code));
            Assert.Equal(["first", "second", "third"], rows.Select(r => r.Label));
        }

        [Fact]
        public async Task A_letter_of_the_code_page_is_held_and_matched_by_a_varchar_column()
        {
            var table = Database.Table<UpsNamed>();

            await table.Upsert(new UpsNamed { Id = "Zo\u00e9", Label = "first" }, cancellationToken: Cancel);
            await table.Upsert(new UpsNamed { Id = "Zo\u00e9", Label = "second" }, cancellationToken: Cancel);
            var added = await table.InsertIfNotExists(new UpsNamed { Id = "Zo\u00e9", Label = "third" }, Cancel);

            Assert.False(added);
            var row = Assert.Single(await table.Query(Cancel));
            Assert.Equal(("Zo\u00e9", "second"), (row.Id, row.Label));
        }

        [Fact]
        public async Task An_emoji_is_stored_as_question_marks_by_a_varchar_column()
        {
            var table = Database.Table<UpsNamed>();

            await table.Upsert(new UpsNamed { Id = "ok\U0001F600", Label = "first" }, cancellationToken: Cancel);

            Assert.Equal("ok??", Assert.Single(await table.Query(Cancel)).Id);
            Assert.Null(await table.QueryKey("ok\U0001F600", Cancel));
        }

        [Fact]
        public async Task An_nvarchar_key_holds_the_value_and_the_second_call_updates_its_row()
        {
            var table = Database.Table<UpsUnicodeNamed>();

            await table.Upsert(new UpsUnicodeNamed { Id = Outside, Label = "first" }, cancellationToken: Cancel);
            await table.Upsert(new UpsUnicodeNamed { Id = Outside, Label = "second" }, cancellationToken: Cancel);
            var added = await table.InsertIfNotExists(new UpsUnicodeNamed { Id = Outside, Label = "third" }, Cancel);

            Assert.False(added);
            var row = Assert.Single(await table.Query(Cancel));
            Assert.Equal((Outside, "second"), (row.Id, row.Label));
            Assert.NotNull(await table.QueryKey(Outside, Cancel));
        }

        [Fact]
        public async Task An_nvarchar_match_column_holds_the_value_and_the_second_call_updates_its_row()
        {
            var table = Database.Table<UpsUnicodeCoded>();

            await table.Upsert(new UpsUnicodeCoded { Code = Outside, Label = "first" }, x => x.Code, cancellationToken: Cancel);
            await table.Upsert(new UpsUnicodeCoded { Code = Outside, Label = "second" }, x => x.Code, cancellationToken: Cancel);
            var added = await table.InsertIfNotExists(new UpsUnicodeCoded { Code = Outside, Label = "third" }, x => x.Code, Cancel);

            Assert.False(added);
            var row = Assert.Single(await table.Query(Cancel));
            Assert.Equal((Outside, "second"), (row.Code, row.Label));
        }

        //2601: a duplicate row in a unique index; 2627: a duplicate key of a constraint
        private static async Task AssertDuplicateKey(Func<Task> call)
        {
            var error = await Assert.ThrowsAsync<SqlException>(call);
            Assert.True(error.Number is 2601 or 2627, error.Message);
        }
    }

    [Table("UpsUnicodeNames")]
    public sealed class UpsUnicodeNamed
    {
        [Column(IsKey = true, KeySource = KeySource.Caller, TypeName = "nvarchar(40)")]
        public string Id { get; set; } = string.Empty;

        [Column(Length = 60)]
        public string? Label { get; set; }
    }

    [Table("UpsUnicodeCodes")]
    public sealed class UpsUnicodeCoded
    {
        [Column(IsKey = true)]
        public int Id { get; set; }

        [Column(TypeName = "nvarchar(40)")]
        public string Code { get; set; } = string.Empty;

        [Column(Length = 60)]
        public string? Label { get; set; }
    }
}
