using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     Materialisation. This is the path with the widest blast radius and it had no coverage
    ///     at all: every read of every consumer goes through it.
    ///
    ///     <para>
    ///     It is also not a simple mapper. The entities of this suite get a reader written by the
    ///     source generator at build time; an entity the generator does not see gets one built at run
    ///     time from the descriptor. Either is cached per type and addresses columns by name.
    ///     </para>
    /// </summary>
    public abstract class ReaderTestsBase(IDatabaseFixture fixture) : IAsyncLifetime
    {
        /// <summary>
        ///     The timestamp the first test writes and expects back. SQL Server stores the offset
        ///     (datetimeoffset), so it takes one that is not UTC, which is what makes the test say
        ///     something. Override for a provider that cannot: Npgsql accepts only UTC, and MySQL
        ///     has no column that keeps the offset.
        /// </summary>
        protected virtual DateTimeOffset MomentValue => new(2026, 9, 6, 14, 30, 15, TimeSpan.FromHours(-4));

        public async ValueTask InitializeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<ReaderShapesRow>().DropTableIfExists(CancellationToken.None);
            await session.Table<ReaderShapesRow>().CreateTable();
        }

        public async ValueTask DisposeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<ReaderShapesRow>().DropTableIfExists(CancellationToken.None);
            GC.SuppressFinalize(this);
        }

        [Fact]
        public async Task A_row_survives_the_write_read_cycle_intact()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var id = await session.Table<ReaderShapesRow>().NewKey();
            var moment = MomentValue;

            await session.Table<ReaderShapesRow>().Insert(new ReaderShapesRow
            {
                Id = id,
                Text = "présent",
                Count = 17,
                Flag = true,
                Moment = moment,
                Payload = "hello",
            });

            var read = await session.Table<ReaderShapesRow>().QueryKey(id);

            Assert.NotNull(read);
            Assert.Equal("présent", read.Text);
            Assert.Equal(17, read.Count);
            Assert.True(read.Flag);
            Assert.Equal(moment, read.Moment);
            Assert.Equal("hello", read.Payload);
        }

        [Fact]
        public async Task A_null_text_column_reads_back_as_null()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var id = await session.Table<ReaderShapesRow>().NewKey();

            await session.Table<ReaderShapesRow>().Insert(new ReaderShapesRow
            {
                Id = id,
                Text = null,
                Count = 0,
                Payload = "x",
            });

            var read = await session.Table<ReaderShapesRow>().QueryKey(id);

            Assert.NotNull(read);
            Assert.Null(read.Text);
        }

        [Fact]
        public async Task A_non_ascii_value_survives_the_cycle()
        {
            //The columns this library creates for strings are varchar, not nvarchar. Whatever
            //arrives here is what a consumer actually gets back.
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var id = await session.Table<ReaderShapesRow>().NewKey();

            await session.Table<ReaderShapesRow>().Insert(new ReaderShapesRow { Id = id, Text = "Renée", Payload = "x" });

            var read = await session.Table<ReaderShapesRow>().QueryKey(id);

            Assert.Equal("Renée", read!.Text);
        }

        [Fact]
        public async Task An_empty_result_set_reads_as_an_empty_list()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            var rows = await session.Query<ReaderShapesRow>(TestSql.Quote(fixture, "SELECT [Id],[Text],[Count],[Flag],[Moment],[Payload] FROM [ReaderShapes] WHERE [Count] = @Count"), new { Count = -999 });

            Assert.Empty(rows);
        }

        [Fact]
        public async Task A_missing_row_reads_as_null_rather_than_throwing()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            var missing = await session.Table<ReaderShapesRow>().QueryKey("no-such-key");

            Assert.Null(missing);
        }

        [Fact]
        public async Task A_reordered_select_still_lands_each_value_in_its_own_property()
        {
            //Before columns were bound by name this threw: the reordering put a plain string where
            //the JSON column was expected and deserialisation failed. That was the lucky case —
            //see the test below for the one that did not fail.
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var id = await session.Table<ReaderShapesRow>().NewKey();
            await session.Table<ReaderShapesRow>().Insert(new ReaderShapesRow { Id = id, Text = "text-value", Payload = "payload-value" });

            var rows = await session.Query<ReaderShapesRow>(TestSql.Quote(fixture, "SELECT [Id],[Payload],[Count],[Flag],[Moment],[Text] FROM [ReaderShapes] WHERE [Id] = @Id"), new { Id = id });

            var row = Assert.Single(rows);
            Assert.Equal("text-value", row.Text);
            Assert.Equal("payload-value", row.Payload);
        }

        [Fact]
        public async Task A_select_that_omits_a_column_names_the_one_it_is_missing()
        {
            //Reading by name turns a misalignment into a failure that says which column it wanted,
            //instead of an index that means nothing to the caller.
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var id = await session.Table<ReaderShapesRow>().NewKey();
            await session.Table<ReaderShapesRow>().Insert(new ReaderShapesRow { Id = id, Text = "value", Payload = "x" });

            var exception = await Assert.ThrowsAnyAsync<Exception>(() => session.Query<ReaderShapesRow>(TestSql.Quote(fixture, "SELECT [Id],[Count],[Flag],[Moment],[Payload] FROM [ReaderShapes] WHERE [Id] = @Id"), new { Id = id }));

            Assert.Contains("Text", exception.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task Extra_columns_in_the_select_are_ignored()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var id = await session.Table<ReaderShapesRow>().NewKey();
            await session.Table<ReaderShapesRow>().Insert(new ReaderShapesRow { Id = id, Text = "kept", Count = 4, Payload = "x" });

            var rows = await session.Query<ReaderShapesRow>(TestSql.Quote(fixture, "SELECT *, 1 AS [Unrelated] FROM [ReaderShapes] WHERE [Id] = @Id"), new { Id = id });

            var row = Assert.Single(rows);
            Assert.Equal("kept", row.Text);
            Assert.Equal(4, row.Count);
        }

        [Fact]
        public async Task Columns_are_bound_by_name_not_by_position()
        {
            //The case this was all about. The reader used to address columns by ordinal in
            //descriptor order, so a reordering that swapped two columns of the same shape gave no
            //sign at all: no exception, no warning, just an object whose fields held each other's
            //values.
            //
            //It mattered because raw SQL is a supported entry point. A consumer writing SELECT *
            //relied on the physical column order of the table matching the property order of the
            //type — which nothing enforces, and which an ALTER TABLE can change. See issue #25.
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<TwoTextsRow>().DropTableIfExists(CancellationToken.None);
            await session.Table<TwoTextsRow>().CreateTable();
            try
            {
                var id = await session.Table<TwoTextsRow>().NewKey();
                await session.Table<TwoTextsRow>().Insert(new TwoTextsRow { Id = id, First = "one", Second = "two" });

                var rows = await session.Query<TwoTextsRow>(TestSql.Quote(fixture, "SELECT [Id],[Second],[First] FROM [TwoTexts] WHERE [Id] = @Id"), new { Id = id });

                var row = Assert.Single(rows);

                Assert.Equal("one", row.First);
                Assert.Equal("two", row.Second);
            }
            finally
            {
                await session.Table<TwoTextsRow>().DropTableIfExists(CancellationToken.None);
            }
        }
    }
}
