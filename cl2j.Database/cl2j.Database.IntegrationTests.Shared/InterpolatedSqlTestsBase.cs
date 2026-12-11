using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     <c>Sql(...)</c> on a server, from the database and from a session in a transaction: every
    ///     value of the interpolated string reaches the server as a parameter, with the placeholder of
    ///     the provider, and never as text.
    ///
    ///     <para>
    ///     The text of an interpolated string is fixed at compile time, so it cannot go through
    ///     <see cref="TestSql.Quote(System.Data.Common.DbConnection, string)"/>. The table and its
    ///     columns have lower-case names written unquoted instead, which the three providers read as
    ///     the same identifiers: PostgreSQL folds an unquoted name to lower case.
    ///     </para>
    /// </summary>
    public abstract class InterpolatedSqlTestsBase(IDatabaseFixture fixture) : IAsyncLifetime
    {
        private ServiceProvider provider = null!;
        private IDatabase database = null!;

        /// <summary>The database under test, for a provider's own tests.</summary>
        protected IDatabase Database => database;

        protected static CancellationToken Cancel => TestContext.Current.CancellationToken;

        public async ValueTask InitializeAsync()
        {
            var services = new ServiceCollection();
            fixture.AddDatabase(services, null, o => o.ConnectionString = fixture.ConnectionString);
            provider = services.BuildServiceProvider();
            database = provider.GetRequiredService<IDatabase>();

            await database.Table<SqlRow>().DropTableIfExists(Cancel);
            await database.Table<SqlRow>().CreateTable(Cancel);
            await database.Table<SqlRow>().BulkInsert(
            [
                new SqlRow { Id = "a", Label = "apple", Quantity = 1 },
                new SqlRow { Id = "b", Label = "banana", Quantity = 5 },
                new SqlRow { Id = "c", Label = "cherry", Quantity = 9 },
            ], Cancel);
        }

        public async ValueTask DisposeAsync()
        {
            await database.Table<SqlRow>().DropTableIfExists(CancellationToken.None);
            await provider.DisposeAsync();
            GC.SuppressFinalize(this);
        }

        protected static List<string> Ids(IEnumerable<SqlRow> rows) => [.. rows.Select(r => r.Id).Order(StringComparer.Ordinal)];

        [Fact]
        [Exercises("SqlStatement.Query<T>(CancellationToken)")]
        public async Task Query_reads_the_rows_its_parameters_select()
        {
            var min = 5;
            var excluded = "cherry";

            var rows = await database.Sql($"SELECT id, label, quantity FROM sql_rows WHERE quantity >= {min} AND label <> {excluded}").Query<SqlRow>(Cancel);

            var row = Assert.Single(rows);
            Assert.Equal("b", row.Id);
            Assert.Equal("banana", row.Label);
            Assert.Equal(5, row.Quantity);
        }

        [Fact]
        [Exercises("SqlStatement.QuerySingle<T>(CancellationToken)")]
        public async Task QuerySingle_reads_the_row_its_parameter_selects_or_nothing()
        {
            var id = "c";
            var missing = "z";

            var row = await database.Sql($"SELECT id, label, quantity FROM sql_rows WHERE id = {id}").QuerySingle<SqlRow>(Cancel);
            var none = await database.Sql($"SELECT id, label, quantity FROM sql_rows WHERE id = {missing}").QuerySingle<SqlRow>(Cancel);

            Assert.Equal("cherry", row!.Label);
            Assert.Null(none);
        }

        [Fact]
        [Exercises("SqlStatement.QueryStream<T>(CancellationToken)")]
        public async Task QueryStream_streams_the_rows_its_parameters_select()
        {
            var low = 1;
            var high = 5;

            var rows = new List<SqlRow>();
            await foreach (var row in database.Sql($"SELECT id, label, quantity FROM sql_rows WHERE quantity BETWEEN {low} AND {high}").QueryStream<SqlRow>(Cancel))
                rows.Add(row);

            Assert.Equal(["a", "b"], Ids(rows));
        }

        [Fact]
        [Exercises("SqlStatement.Execute(CancellationToken)")]
        public async Task Execute_writes_every_value_as_a_parameter_a_null_included()
        {
            var id = "d";
            string? label = null;
            var quantity = 3;

            var inserted = await database.Sql($"INSERT INTO sql_rows (id, label, quantity) VALUES ({id}, {label}, {quantity})").Execute(Cancel);
            var updated = await database.Sql($"UPDATE sql_rows SET quantity = {quantity} WHERE quantity > {quantity}").Execute(Cancel);

            Assert.Equal(1, inserted);
            Assert.Equal(2, updated);
            var row = await database.Table<SqlRow>().QueryKey("d", Cancel);
            Assert.Null(row!.Label);
            Assert.Equal(3, row.Quantity);
        }

        //The optional filter: a null hole is declared as its type, so the server knows the type of
        //{x} IS NULL. PostgreSQL refuses a parameter whose type it cannot determine (42P18).
        [Fact]
        public async Task An_optional_filter_on_a_nullable_int_reads_every_row_when_null_and_filters_when_set()
        {
            int? none = null;
            int? five = 5;

            var all = await database.Sql($"SELECT id, label, quantity FROM sql_rows WHERE ({none} IS NULL OR quantity = {none})").Query<SqlRow>(Cancel);
            var filtered = await database.Sql($"SELECT id, label, quantity FROM sql_rows WHERE ({five} IS NULL OR quantity = {five})").Query<SqlRow>(Cancel);

            Assert.Equal(["a", "b", "c"], Ids(all));
            Assert.Equal(["b"], Ids(filtered));
        }

        [Fact]
        public async Task An_optional_filter_on_a_nullable_string_reads_every_row_when_null_and_filters_when_set()
        {
            string? none = null;
            string? cherry = "cherry";

            var all = await database.Sql($"SELECT id, label, quantity FROM sql_rows WHERE ({none} IS NULL OR label = {none})").Query<SqlRow>(Cancel);
            var filtered = await database.Sql($"SELECT id, label, quantity FROM sql_rows WHERE ({cherry} IS NULL OR label = {cherry})").Query<SqlRow>(Cancel);

            Assert.Equal(["a", "b", "c"], Ids(all));
            Assert.Equal(["c"], Ids(filtered));
        }

        [Fact]
        public async Task An_injection_attempt_in_a_hole_is_compared_as_a_value_never_run_as_SQL()
        {
            var attack = "' OR 1=1 --";
            var drop = "x'; DROP TABLE sql_rows; --";

            var matched = await database.Sql($"SELECT id, label, quantity FROM sql_rows WHERE label = {attack}").Query<SqlRow>(Cancel);
            await database.Sql($"UPDATE sql_rows SET label = {drop} WHERE id = {"a"}").Execute(Cancel);
            await database.Sql($"INSERT INTO sql_rows (id, label, quantity) VALUES ({"e"}, {attack}, {0})").Execute(Cancel);

            Assert.Empty(matched);
            Assert.Equal(drop, (await database.Table<SqlRow>().QueryKey("a", Cancel))!.Label);
            var found = await database.Sql($"SELECT id, label, quantity FROM sql_rows WHERE label = {attack}").Query<SqlRow>(Cancel);
            Assert.Equal(["e"], Ids(found));
            Assert.Equal(4, (await database.Table<SqlRow>().Query(Cancel)).Count);
        }

        [Fact]
        public async Task Doubled_braces_of_the_text_reach_the_server_as_one_and_braces_in_a_value_stay_in_the_value()
        {
            await database.Table<SqlRow>().Insert(new SqlRow { Id = "f", Label = "{literal}", Quantity = 0 }, Cancel);
            await database.Table<SqlRow>().Insert(new SqlRow { Id = "g", Label = "{held}", Quantity = 0 }, Cancel);
            var held = "{held}";

            var rows = await database.Sql($"SELECT id, label, quantity FROM sql_rows WHERE label = '{{literal}}' OR label = {held}").Query<SqlRow>(Cancel);

            Assert.Equal(["f", "g"], Ids(rows));
        }

        [Fact]
        [Exercises("SqlStatement.Query<T>(CancellationToken)")]
        [Exercises("SqlStatement.QuerySingle<T>(CancellationToken)")]
        [Exercises("SqlStatement.QueryStream<T>(CancellationToken)")]
        [Exercises("SqlStatement.Execute(CancellationToken)")]
        public async Task On_a_session_every_operation_runs_in_its_transaction()
        {
            var id = "h";
            var label = "pending";
            var quantity = 7;

            await using (var session = await database.BeginTransaction(cancellationToken: Cancel))
            {
                Assert.Equal(1, await session.Sql($"INSERT INTO sql_rows (id, label, quantity) VALUES ({id}, {label}, {quantity})").Execute(Cancel));

                var rows = await session.Sql($"SELECT id, label, quantity FROM sql_rows WHERE label = {label}").Query<SqlRow>(Cancel);
                var row = await session.Sql($"SELECT id, label, quantity FROM sql_rows WHERE id = {id}").QuerySingle<SqlRow>(Cancel);
                var streamed = new List<SqlRow>();
                await foreach (var each in session.Sql($"SELECT id, label, quantity FROM sql_rows WHERE quantity = {quantity}").QueryStream<SqlRow>(Cancel))
                    streamed.Add(each);

                Assert.Equal(["h"], Ids(rows));
                Assert.Equal("pending", row!.Label);
                Assert.Equal(["h"], Ids(streamed));
            }

            //Disposed without a commit: the insert was in the transaction, and is gone.
            Assert.Null(await database.Table<SqlRow>().QueryKey("h", Cancel));
        }

        [Fact]
        public async Task On_a_committed_session_the_rows_it_wrote_persist()
        {
            var id = "i";

            await using (var session = await database.BeginTransaction(cancellationToken: Cancel))
            {
                await session.Sql($"INSERT INTO sql_rows (id, label, quantity) VALUES ({id}, {"kept"}, {2})").Execute(Cancel);
                await session.Commit(Cancel);
            }

            Assert.Equal("kept", (await database.Table<SqlRow>().QueryKey("i", Cancel))!.Label);
        }
    }

    [Table("sql_rows")]
    public sealed class SqlRow
    {
        [Column(Name = "id", Key = KeyType.Key, Length = 20)]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "label", Length = 100)]
        public string? Label { get; set; }

        [Column(Name = "quantity")]
        public int Quantity { get; set; }
    }
}
