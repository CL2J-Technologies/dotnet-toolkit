using cl2j.Database.DataAnnotations;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     The filter of a table view is bound as the column it filters on, and still finds its rows,
    ///     on every provider: a <c>varchar</c> key given through <c>Query</c>, <c>QuerySingle</c>,
    ///     <c>QueryStream</c> and <c>Exists</c>. What the declaration changes on SQL Server (an index
    ///     seek instead of a scan) is proved by <c>TableViewFilterPlanTests</c>; the declared types are
    ///     proved by the unit tests of the filter.
    /// </summary>
    public abstract class TableViewFilterTestsBase(IDatabaseFixture fixture) : IAsyncLifetime
    {
        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        public async ValueTask InitializeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<FilteredRow>().DropTableIfExists(Cancel);
            await session.Table<FilteredRow>().CreateTable(Cancel);
            await session.Table<FilteredRow>().BulkInsert(
            [
                new FilteredRow { Code = "f-1", Label = "one" },
                new FilteredRow { Code = "f-2", Label = "two" },
                new FilteredRow { Code = "f-3", Label = "two" },
            ], Cancel);
        }

        public async ValueTask DisposeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<FilteredRow>().DropTableIfExists(CancellationToken.None);
            GC.SuppressFinalize(this);
        }

        [Fact]
        public async Task Query_finds_the_rows_of_a_varchar_key_filter()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            var rows = await session.Table<FilteredRow>().Query(new { Code = "f-2" }, Cancel);
            var none = await session.Table<FilteredRow>().Query(new { Code = "f-9" }, Cancel);
            var both = await session.Table<FilteredRow>().Query(new { Code = "f-2", Label = "two" }, Cancel);

            Assert.Equal("f-2", Assert.Single(rows).Code);
            Assert.Empty(none);
            Assert.Equal("f-2", Assert.Single(both).Code);
        }

        [Fact]
        public async Task QuerySingle_finds_the_row_of_a_varchar_key_filter()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            var row = await session.Table<FilteredRow>().QuerySingle(new { Code = "f-3" }, Cancel);
            var none = await session.Table<FilteredRow>().QuerySingle(new { Code = "f-9" }, Cancel);

            Assert.Equal("two", row!.Label);
            Assert.Null(none);
        }

        [Fact]
        public async Task QueryStream_streams_the_rows_of_a_varchar_key_filter()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            var rows = new List<FilteredRow>();
            await foreach (var row in session.Table<FilteredRow>().QueryStream(new { Code = "f-1" }, Cancel))
                rows.Add(row);

            Assert.Equal("one", Assert.Single(rows).Label);
        }

        [Fact]
        public async Task Exists_answers_for_a_varchar_key_filter()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            Assert.True(await session.Table<FilteredRow>().Exists(new { Code = "f-1" }, Cancel));
            Assert.False(await session.Table<FilteredRow>().Exists(new { Code = "f-9" }, Cancel));
        }
    }

    //A varchar key whose name is not Id (a filter names the column, so the column is named as its
    //property): nothing in the filter says it is a key, and the column is
    //not Unicode, which is what a parameter bound from the filter's own type would be.
    [Table("filtered_rows")]
    public sealed class FilteredRow
    {
        [Column(Name = "Code", IsKey = true, Length = 20, TypeName = "varchar(20)")]
        public string Code { get; set; } = string.Empty;

        [Column(Name = "Label", Length = 50)]
        public string Label { get; set; } = string.Empty;
    }
}
