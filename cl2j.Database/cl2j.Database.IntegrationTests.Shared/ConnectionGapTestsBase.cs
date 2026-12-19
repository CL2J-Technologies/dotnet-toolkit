using cl2j.Database.Exceptions;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     The members and branches of a table and a session that the other classes here do not
    ///     reach: the generic shorthands, the conditional creation, the query-by-example forms, and
    ///     the key checks.
    /// </summary>
    public abstract class ConnectionGapTestsBase(IDatabaseFixture fixture) : IAsyncLifetime
    {
        public async ValueTask InitializeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<FacadeRow>().DropTableIfExists(CancellationToken.None);
            await session.Table<PlainKeyedRow>().DropTableIfExists(CancellationToken.None);
            await session.Table<FacadeRow>().CreateTable();
        }

        public async ValueTask DisposeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<FacadeRow>().DropTableIfExists(CancellationToken.None);
            await session.Table<PlainKeyedRow>().DropTableIfExists(CancellationToken.None);
            GC.SuppressFinalize(this);
        }

        [Fact]
        [Exercises("IDatabaseTable`1.CreateTableIfRequired(CancellationToken)")]
        public async Task CreateTableIfRequired_creates_a_missing_table_and_leaves_an_existing_one_alone()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            Assert.False(await session.Table<PlainKeyedRow>().TableExists());

            await session.Table<PlainKeyedRow>().CreateTableIfRequired();
            Assert.True(await session.Table<PlainKeyedRow>().TableExists());

            await session.Table<PlainKeyedRow>().Insert(new PlainKeyedRow { Code = "kept", Label = "x" });
            await session.Table<PlainKeyedRow>().CreateTableIfRequired();

            Assert.NotNull(await session.Table<PlainKeyedRow>().QueryKey("kept"));
        }

        [Fact]
        [Exercises("IDatabaseTable`1.DropTable(CancellationToken)")]
        public async Task The_generic_DropTable_removes_the_table()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            await session.Table<FacadeRow>().DropTable();

            Assert.False(await session.Table<FacadeRow>().TableExists());
        }

        [Fact]
        [Exercises("IDatabaseTable`1.DropTableIfExists(CancellationToken)")]
        public async Task The_generic_DropTableIfExists_is_quiet_about_a_table_that_is_not_there()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            await session.Table<FacadeRow>().DropTableIfExists();
            await session.Table<FacadeRow>().DropTableIfExists();

            Assert.False(await session.Table<FacadeRow>().TableExists());
        }

        [Fact]
        public async Task Insert_of_a_string_key_has_no_generated_value_to_hand_back()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<PlainKeyedRow>().CreateTable();

            var generated = await session.Table<PlainKeyedRow>().Insert<string>(new PlainKeyedRow { Code = "mine", Label = "x" });

            Assert.Null(generated);
            Assert.NotNull(await session.Table<PlainKeyedRow>().QueryKey("mine"));
        }

        [Fact]
        [Exercises("IDatabaseTable`1.BulkInsert(IEnumerable`1, CancellationToken)")]
        public async Task BulkInsert_fills_in_the_generated_keys_before_writing()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var rows = Enumerable.Range(0, 20)
                .Select(i => new FacadeRow { Name = $"n{i}", Quantity = i, Moment = DateTimeOffset.UtcNow })
                .ToList();

            await session.Table<FacadeRow>().BulkInsert(rows);

            Assert.All(rows, r => Assert.StartsWith("fac_", r.Id, StringComparison.Ordinal));
            Assert.Equal(20, rows.Select(r => r.Id).Distinct().Count());

            var read = await session.Table<FacadeRow>().QueryKeys(rows.Select(r => (object)r.Id));
            Assert.Equal(20, read.Count);
        }

        [Fact]
        [Exercises("IDatabaseSession.Execute(String, Object, CancellationToken)")]
        public async Task Execute_binds_the_properties_of_its_argument()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<FacadeRow>().Insert(new FacadeRow { Name = "a", Quantity = 1, Moment = DateTimeOffset.UtcNow });

            var touched = await session.Execute(TestSql.Quote(fixture, "UPDATE [Facade] SET [Quantity] = @Quantity WHERE [Name] = @Name"), new { Quantity = 5, Name = "a" });

            Assert.Equal(1, touched);
            var read = await session.Table<FacadeRow>().Query(new { Name = "a" });
            Assert.Equal(5, Assert.Single(read).Quantity);
        }

        [Fact]
        public async Task BuildSelectStatement_lists_the_columns_and_appends_a_suffix()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            var plain = await session.Table<FacadeRow>().BuildSelectStatement();
            var suffixed = await session.Table<FacadeRow>().BuildSelectStatement(TestSql.Quote(fixture, "WHERE [Quantity] = 1"));

            Assert.Equal(TestSql.Quote(fixture, "SELECT [Id],[Name],[Quantity],[Moment] FROM [Facade]"), plain);
            Assert.Equal(plain + TestSql.Quote(fixture, " WHERE [Quantity] = 1"), suffixed);
        }

        [Fact]
        [Exercises("IDatabaseTable`1.Query(Object, CancellationToken)")]
        public async Task Query_by_example_filters_and_a_null_example_does_not()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<FacadeRow>().Insert(new FacadeRow { Name = "a", Quantity = 1, Moment = DateTimeOffset.UtcNow });
            await session.Table<FacadeRow>().Insert(new FacadeRow { Name = "b", Quantity = 2, Moment = DateTimeOffset.UtcNow });

            var filtered = await session.Table<FacadeRow>().Query(new { Name = "b" });
            var everything = await session.Table<FacadeRow>().Query((object?)null);

            Assert.Equal("b", Assert.Single(filtered).Name);
            Assert.Equal(2, everything.Count);
        }

        [Fact]
        [Exercises("IDatabaseTable`1.QuerySingle(Object, CancellationToken)")]
        public async Task QuerySingle_by_example_finds_the_row_or_reports_none()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var row = new FacadeRow { Name = "a", Quantity = 1, Moment = DateTimeOffset.UtcNow };
            await session.Table<FacadeRow>().Insert(row);

            var found = await session.Table<FacadeRow>().QuerySingle((object)new { row.Id });
            var missing = await session.Table<FacadeRow>().QuerySingle((object)new { Id = "fac_missing" });

            Assert.Equal("a", found!.Name);
            Assert.Null(missing);
        }

        [Fact]
        public async Task QueryKey_on_a_type_with_two_keys_is_refused_by_name()
        {
            //There is no table behind TwoKeysRow: the check runs before anything is sent.
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            var ex = await Assert.ThrowsAsync<DatabaseException>(() => session.Table<TwoKeysRow>().QueryKey("a"));

            Assert.Contains("exactly one key", ex.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task UpdateColumn_with_no_value_for_a_timestamp_stamps_the_current_time()
        {
            //A null for a DateTimeOffset column with no declared default is replaced by "now"
            //rather than written as NULL (the column is NOT NULL). Characterised, not endorsed.
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var row = new FacadeRow { Name = "a", Quantity = 1, Moment = new DateTimeOffset(2001, 1, 1, 0, 0, 0, TimeSpan.Zero) };
            await session.Table<FacadeRow>().Insert(row);
            var before = DateTimeOffset.UtcNow.AddMinutes(-1);

            await session.Table<FacadeRow>().UpdateColumn(row, "Moment", (DateTimeOffset?)null);

            var read = await session.Table<FacadeRow>().QueryKey(row.Id);
            Assert.True(read!.Moment > before, $"Moment was {read.Moment:O}");
        }

        [Fact]
        public async Task UpdateColumn_on_a_column_that_does_not_exist_is_refused()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var row = new FacadeRow { Name = "a", Quantity = 1, Moment = DateTimeOffset.UtcNow };
            await session.Table<FacadeRow>().Insert(row);

            await Assert.ThrowsAnyAsync<Exception>(() => session.Table<FacadeRow>().UpdateColumn(row, "NoSuchColumn", 1));
        }

        [Fact]
        [Exercises("IDatabaseTable`1.Delete(T, CancellationToken)")]
        public async Task Delete_by_entity_removes_the_row_with_that_key()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var doomed = new FacadeRow { Name = "doomed", Quantity = 1, Moment = DateTimeOffset.UtcNow };
            var survivor = new FacadeRow { Name = "survivor", Quantity = 2, Moment = DateTimeOffset.UtcNow };
            await session.Table<FacadeRow>().Insert(doomed);
            await session.Table<FacadeRow>().Insert(survivor);

            await session.Table<FacadeRow>().Delete(doomed);

            var left = Assert.Single(await session.Table<FacadeRow>().Query());
            Assert.Equal(survivor.Id, left.Id);
        }
    }
}
