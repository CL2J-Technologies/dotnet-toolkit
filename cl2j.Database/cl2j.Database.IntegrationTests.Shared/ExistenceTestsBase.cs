using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     TableExists and DropTable used to answer rather than report. TableExists ran
    ///     SELECT TOP 1 * against the table and read any exception as "no"; DropTable had an empty
    ///     catch, so a failed drop looked exactly like a successful one. Both turned an
    ///     infrastructure problem into a plausible but wrong answer.
    /// </summary>
    public abstract class ExistenceTestsBase(IDatabaseFixture fixture)
    {
        [Fact]
        [Exercises("IDatabaseTable`1.CreateTable(CancellationToken)")]
        [Exercises("IDatabaseTable`1.TableExists(CancellationToken)")]
        public async Task A_table_that_was_created_is_reported_as_existing()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<TransactedRow>().DropTableIfExists(CancellationToken.None);
            await session.Table<TransactedRow>().CreateTable();
            try
            {
                Assert.True(await session.Table<TransactedRow>().TableExists());
            }
            finally
            {
                await session.Table<TransactedRow>().DropTableIfExists(CancellationToken.None);
            }
        }

        [Fact]
        public async Task A_table_that_was_never_created_is_reported_as_missing()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<TransactedRow>().DropTableIfExists(CancellationToken.None);

            Assert.False(await session.Table<TransactedRow>().TableExists());
        }

        [Fact]
        public async Task Dropping_a_table_that_is_not_there_is_an_error_rather_than_a_shrug()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<TransactedRow>().DropTableIfExists(CancellationToken.None);

            await Assert.ThrowsAsync(fixture.ServerExceptionType,
                () => session.Table<TransactedRow>().DropTable(CancellationToken.None));
        }

        [Fact]
        [Exercises("IDatabaseTable`1.DropTableIfExists(CancellationToken)")]
        public async Task Drop_table_if_exists_is_still_the_forgiving_one()
        {
            //Which is where "only if it is there" belongs, rather than inside DropTable.
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            await session.Table<TransactedRow>().DropTableIfExists(CancellationToken.None);
            await session.Table<TransactedRow>().DropTableIfExists(CancellationToken.None);

            Assert.False(await session.Table<TransactedRow>().TableExists());
        }

        [Fact]
        public async Task A_filter_that_matches_several_rows_answers_Exists_and_QuerySingle()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var table = session.Table<TransactedRow>();
            await table.DropTableIfExists(CancellationToken.None);
            await table.CreateTable();
            try
            {
                await table.Insert(new TransactedRow { Id = "1", Label = "same" });
                await table.Insert(new TransactedRow { Id = "2", Label = "same" });

                Assert.True(await table.Exists(new { Label = "same" }, CancellationToken.None));
                Assert.Equal("same", (await table.QuerySingle(new { Label = "same" }, CancellationToken.None))!.Label);
                Assert.False(await table.Exists(new { Label = "other" }, CancellationToken.None));
                Assert.Null(await table.QuerySingle(new { Label = "other" }, CancellationToken.None));
            }
            finally
            {
                await table.DropTableIfExists(CancellationToken.None);
            }
        }
    }
}
