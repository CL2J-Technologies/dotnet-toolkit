using cl2j.Database.DataAnnotations;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     The database members that no other test here exercised against a server with a value read
    ///     back: the <c>Type</c> forms of the table statements, and the overloads taking a token and a
    ///     transaction that the other classes call through their shorter forms only. Each test is
    ///     named after its member and asserts what the server holds afterwards.
    ///
    ///     <para>
    ///     <c>IntegrationMapTests</c> in <c>cl2j.Database.Tests</c> is what listed them: every member in
    ///     its scope needs an <see cref="ExercisesAttribute"/> test in this suite.
    ///     </para>
    /// </summary>
    public abstract class SurfaceGapTestsBase(IDatabaseFixture fixture) : IAsyncLifetime
    {
        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        public async ValueTask InitializeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<SurfaceGapRow>().DropTableIfExists(CancellationToken.None);
            await session.Table<SurfaceGapRow>().CreateTable();
        }

        public async ValueTask DisposeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<SurfaceGapRow>().DropTableIfExists(CancellationToken.None);
            GC.SuppressFinalize(this);
        }

        private async Task<string> WhereName(System.Data.Common.DbConnection connection)
            => await fixture.Database.Use(connection).Table<SurfaceGapRow>().BuildSelectStatement(TestSql.Quote(fixture, "WHERE [Name] = @Name"));

        [Fact]
        [Exercises("DatabaseTable`1.TableExists(CancellationToken)")]
        public async Task TableExists_by_type_tells_a_created_table_from_a_dropped_one()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            var before = await session.Table<SurfaceGapRow>().TableExists(Cancel);
            await session.Table<SurfaceGapRow>().DropTable();
            var after = await session.Table<SurfaceGapRow>().TableExists(Cancel);

            Assert.True(before);
            Assert.False(after);
        }

        [Fact]
        [Exercises("DatabaseTable`1.CreateTable(CancellationToken)")]
        public async Task CreateTable_by_type_creates_a_table_that_keeps_a_row()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<SurfaceGapRow>().DropTable();

            await session.Table<SurfaceGapRow>().CreateTable(Cancel);

            Assert.True(await session.Table<SurfaceGapRow>().TableExists());
            var row = new SurfaceGapRow { Name = "created", Quantity = 4 };
            await session.Table<SurfaceGapRow>().Insert(row);
            var read = await session.Table<SurfaceGapRow>().QueryKey(row.Id);
            Assert.Equal("created", read!.Name);
            Assert.Equal(4, read.Quantity);
        }

        [Fact]
        [Exercises("DatabaseTable`1.DropTable(CancellationToken)")]
        public async Task DropTable_by_type_removes_the_table()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            Assert.True(await session.Table<SurfaceGapRow>().TableExists());

            await session.Table<SurfaceGapRow>().DropTable(Cancel);

            Assert.False(await session.Table<SurfaceGapRow>().TableExists());
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        [Exercises("IDatabaseSession.Execute(String, Object, CancellationToken)")]
        public async Task Execute_with_a_transaction_changes_the_row_only_once_committed(bool commit)
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var row = new SurfaceGapRow { Name = "a", Quantity = 1 };
            await session.Table<SurfaceGapRow>().Insert(row);
            var update = TestSql.Quote(fixture, "UPDATE [SurfaceGap] SET [Quantity] = @Quantity WHERE [Id] = @Id");

            int touched;
            await using (var transaction = await connection.BeginTransactionAsync(Cancel))
            {
                touched = await fixture.Database.Use(connection, transaction).Execute(update, new { Quantity = 7, row.Id }, Cancel);
                if (commit)
                    await transaction.CommitAsync(Cancel);
                else
                    await transaction.RollbackAsync(Cancel);
            }

            Assert.Equal(1, touched);
            Assert.Equal(commit ? 7 : 1, (await session.Table<SurfaceGapRow>().QueryKey(row.Id))!.Quantity);
        }

        [Fact]
        [Exercises("DatabaseTable`1.QueryKey(Object, CancellationToken)")]
        public async Task QueryKey_with_a_transaction_reads_the_row_the_transaction_wrote()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<SurfaceGapRow>().Insert(new SurfaceGapRow { Name = "outside", Quantity = 1 });

            await using var transaction = await connection.BeginTransactionAsync(Cancel);
            var row = new SurfaceGapRow { Name = "inside", Quantity = 2 };
            await fixture.Database.Use(connection, transaction).Table<SurfaceGapRow>().Insert(row, Cancel);
            var read = await fixture.Database.Use(connection, transaction).Table<SurfaceGapRow>().QueryKey(row.Id, Cancel);
            await transaction.RollbackAsync(Cancel);

            Assert.Equal(row.Id, read!.Id);
            Assert.Equal("inside", read.Name);
            Assert.Equal(2, read.Quantity);
            Assert.Null(await session.Table<SurfaceGapRow>().QueryKey(row.Id));
        }

        [Fact]
        [Exercises("IDatabaseSession.QuerySingle<T>(String, Object, CancellationToken)")]
        public async Task QuerySingle_with_a_statement_returns_the_matching_row()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<SurfaceGapRow>().Insert(new SurfaceGapRow { Name = "a", Quantity = 1 });
            var wanted = new SurfaceGapRow { Name = "b", Quantity = 2 };
            await session.Table<SurfaceGapRow>().Insert(wanted);
            await session.Table<SurfaceGapRow>().Insert(new SurfaceGapRow { Name = "c", Quantity = 3 });

            var read = await session.QuerySingle<SurfaceGapRow>(await WhereName(connection), new { Name = "b" });

            Assert.Equal(wanted.Id, read!.Id);
            Assert.Equal(2, read.Quantity);
        }

        [Fact]
        [Exercises("IDatabaseSession.QuerySingle<T>(String, Object, CancellationToken)")]
        public async Task QuerySingle_with_a_statement_and_a_transaction_reads_the_row_the_transaction_wrote()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<SurfaceGapRow>().Insert(new SurfaceGapRow { Name = "outside", Quantity = 1 });

            await using var transaction = await connection.BeginTransactionAsync(Cancel);
            var row = new SurfaceGapRow { Name = "inside", Quantity = 2 };
            await fixture.Database.Use(connection, transaction).Table<SurfaceGapRow>().Insert(row, Cancel);
            var read = await fixture.Database.Use(connection, transaction).QuerySingle<SurfaceGapRow>(await WhereName(connection), new { Name = "inside" }, Cancel);
            await transaction.RollbackAsync(Cancel);

            Assert.Equal(row.Id, read!.Id);
            Assert.Equal(2, read.Quantity);
            Assert.Null(await session.QuerySingle<SurfaceGapRow>(await WhereName(connection), new { Name = "inside" }));
        }
    }

    /// <summary>The table of <see cref="SurfaceGapTestsBase"/>.</summary>
    [Table("SurfaceGap")]
    public sealed class SurfaceGapRow
    {
        [Column(Name = "Id", Key = KeyType.AutoGeneratedKey, Length = 40, KeyPrefix = "sg_")]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "Name", Length = 100)]
        public string Name { get; set; } = string.Empty;

        [Column(Name = "Quantity")]
        public int Quantity { get; set; }
    }
}
