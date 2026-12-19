using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     A trap in the annotations, found by these tests rather than by reading.
    ///
    ///     <para>
    ///     An insert that leaves every plain key column out of its column list is right for an
    ///     <c>int IDENTITY</c> column, where the server supplies the value, and wrong for a string
    ///     natural key, where nobody does: the value is dropped from the INSERT and the NOT NULL
    ///     primary key rejects the row.
    ///     </para>
    ///
    ///     <para>
    ///     <c>IsKey = true</c> is the obvious annotation to reach for on a primary key, so the
    ///     failure would land on the most natural reading of the API, and the message names the
    ///     column, not the annotation. These tests pin the rule: a key the server does not supply is
    ///     written like any other column, and an <c>int</c> identity is left to the server.
    ///     </para>
    /// </summary>
    public abstract class StringKeyInsertTestsBase(IDatabaseFixture fixture) : IAsyncLifetime
    {
        public async ValueTask InitializeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<PlainKeyedRow>().DropTableIfExists(CancellationToken.None);
            await session.Table<PlainKeyedRow>().CreateTable();
        }

        public async ValueTask DisposeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<PlainKeyedRow>().DropTableIfExists(CancellationToken.None);
            GC.SuppressFinalize(this);
        }

        [Fact]
        public async Task A_string_key_declared_with_IsKey_is_written_like_any_other_column()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            await session.Table<PlainKeyedRow>().Insert(new PlainKeyedRow { Code = "abc", Label = "anything" });

            var read = await session.Table<PlainKeyedRow>().QueryKey("abc");
            Assert.Equal("anything", read!.Label);
        }

        [Fact]
        public async Task An_int_identity_key_is_still_left_to_the_server()
        {
            //The other half of the rule, and the reason the exclusion existed. An int key is
            //declared IDENTITY(1,1), so sending a value for it is an error rather than a courtesy.
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<IdentityKeyedRow>().DropTableIfExists(CancellationToken.None);
            await session.Table<IdentityKeyedRow>().CreateTable();
            try
            {
                await session.Table<IdentityKeyedRow>().Insert(new IdentityKeyedRow { Label = "server picks the id" });

                var rows = await session.Query<IdentityKeyedRow>(TestSql.Quote(fixture, "SELECT [Id],[Label] FROM [IdentityKeyed]"));

                var row = Assert.Single(rows);
                Assert.True(row.Id > 0);
            }
            finally
            {
                await session.Table<IdentityKeyedRow>().DropTableIfExists(CancellationToken.None);
            }
        }

        [Fact]
        public async Task The_same_shape_works_when_the_key_is_supplied_by_the_caller()
        {
            //The same rule for a key declared as one the caller supplies, which the other test classes here use.
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<AnsiKeyedRow>().DropTableIfExists(CancellationToken.None);
            await session.Table<AnsiKeyedRow>().CreateTable();
            try
            {
                await session.Table<AnsiKeyedRow>().Insert(new AnsiKeyedRow { Code = "abc", Label = "anything" });

                var read = await session.Table<AnsiKeyedRow>().QueryKey("abc");
                Assert.Equal("anything", read!.Label);
            }
            finally
            {
                await session.Table<AnsiKeyedRow>().DropTableIfExists(CancellationToken.None);
            }
        }
    }
}
