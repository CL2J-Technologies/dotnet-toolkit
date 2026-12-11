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
            await connection.DropTableIfExists(typeof(SurfaceGapRow), CancellationToken.None);
            await connection.CreateTable<SurfaceGapRow>();
        }

        public async ValueTask DisposeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            await connection.DropTableIfExists(typeof(SurfaceGapRow), CancellationToken.None);
            GC.SuppressFinalize(this);
        }

        private static string WhereName(System.Data.Common.DbConnection connection)
            => connection.BuildSelectStatement<SurfaceGapRow>(TestSql.Quote(connection, "WHERE [Name] = @Name"));

        [Fact]
        [Exercises("ConnectionExtensions.TableExists(DbConnection, Type, CancellationToken, DbTransaction)")]
        public async Task TableExists_by_type_tells_a_created_table_from_a_dropped_one()
        {
            await using var connection = await fixture.OpenAsync();

            var before = await connection.TableExists(typeof(SurfaceGapRow), Cancel);
            await connection.DropTable<SurfaceGapRow>();
            var after = await connection.TableExists(typeof(SurfaceGapRow), Cancel);

            Assert.True(before);
            Assert.False(after);
        }

        [Fact]
        [Exercises("ConnectionExtensions.CreateTable(DbConnection, Type, CancellationToken, DbTransaction)")]
        public async Task CreateTable_by_type_creates_a_table_that_keeps_a_row()
        {
            await using var connection = await fixture.OpenAsync();
            await connection.DropTable<SurfaceGapRow>();

            await connection.CreateTable(typeof(SurfaceGapRow), Cancel);

            Assert.True(await connection.TableExists<SurfaceGapRow>());
            var row = new SurfaceGapRow { Name = "created", Quantity = 4 };
            await connection.Insert(row);
            var read = await connection.QueryKey<SurfaceGapRow>(row.Id);
            Assert.Equal("created", read!.Name);
            Assert.Equal(4, read.Quantity);
        }

        [Fact]
        [Exercises("ConnectionExtensions.DropTable(DbConnection, Type, CancellationToken, DbTransaction)")]
        public async Task DropTable_by_type_removes_the_table()
        {
            await using var connection = await fixture.OpenAsync();
            Assert.True(await connection.TableExists<SurfaceGapRow>());

            await connection.DropTable(typeof(SurfaceGapRow), Cancel);

            Assert.False(await connection.TableExists<SurfaceGapRow>());
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        [Exercises("ConnectionExtensions.Execute(DbConnection, String, Object, CancellationToken, DbTransaction)")]
        public async Task Execute_with_a_transaction_changes_the_row_only_once_committed(bool commit)
        {
            await using var connection = await fixture.OpenAsync();
            var row = new SurfaceGapRow { Name = "a", Quantity = 1 };
            await connection.Insert(row);
            var update = TestSql.Quote(connection, "UPDATE [SurfaceGap] SET [Quantity] = @Quantity WHERE [Id] = @Id");

            int touched;
            await using (var transaction = await connection.BeginTransactionAsync(Cancel))
            {
                touched = await connection.Execute(update, new { Quantity = 7, row.Id }, Cancel, transaction);
                if (commit)
                    await transaction.CommitAsync(Cancel);
                else
                    await transaction.RollbackAsync(Cancel);
            }

            Assert.Equal(1, touched);
            Assert.Equal(commit ? 7 : 1, (await connection.QueryKey<SurfaceGapRow>(row.Id))!.Quantity);
        }

        [Fact]
        [Exercises("ConnectionExtensions.QueryKey<T>(DbConnection, Object, CancellationToken, DbTransaction)")]
        public async Task QueryKey_with_a_transaction_reads_the_row_the_transaction_wrote()
        {
            await using var connection = await fixture.OpenAsync();
            await connection.Insert(new SurfaceGapRow { Name = "outside", Quantity = 1 });

            await using var transaction = await connection.BeginTransactionAsync(Cancel);
            var row = new SurfaceGapRow { Name = "inside", Quantity = 2 };
            await connection.Insert(row, Cancel, transaction);
            var read = await connection.QueryKey<SurfaceGapRow>(row.Id, Cancel, transaction);
            await transaction.RollbackAsync(Cancel);

            Assert.Equal(row.Id, read!.Id);
            Assert.Equal("inside", read.Name);
            Assert.Equal(2, read.Quantity);
            Assert.Null(await connection.QueryKey<SurfaceGapRow>(row.Id));
        }

        [Fact]
        [Exercises("ConnectionExtensions.QuerySingle<T>(DbConnection, String, Object)")]
        public async Task QuerySingle_with_a_statement_returns_the_matching_row()
        {
            await using var connection = await fixture.OpenAsync();
            await connection.Insert(new SurfaceGapRow { Name = "a", Quantity = 1 });
            var wanted = new SurfaceGapRow { Name = "b", Quantity = 2 };
            await connection.Insert(wanted);
            await connection.Insert(new SurfaceGapRow { Name = "c", Quantity = 3 });

            var read = await connection.QuerySingle<SurfaceGapRow>(WhereName(connection), new { Name = "b" });

            Assert.Equal(wanted.Id, read!.Id);
            Assert.Equal(2, read.Quantity);
        }

        [Fact]
        [Exercises("ConnectionExtensions.QuerySingle<T>(DbConnection, String, Object, CancellationToken, DbTransaction)")]
        public async Task QuerySingle_with_a_statement_and_a_transaction_reads_the_row_the_transaction_wrote()
        {
            await using var connection = await fixture.OpenAsync();
            await connection.Insert(new SurfaceGapRow { Name = "outside", Quantity = 1 });

            await using var transaction = await connection.BeginTransactionAsync(Cancel);
            var row = new SurfaceGapRow { Name = "inside", Quantity = 2 };
            await connection.Insert(row, Cancel, transaction);
            var read = await connection.QuerySingle<SurfaceGapRow>(WhereName(connection), new { Name = "inside" }, Cancel, transaction);
            await transaction.RollbackAsync(Cancel);

            Assert.Equal(row.Id, read!.Id);
            Assert.Equal(2, read.Quantity);
            Assert.Null(await connection.QuerySingle<SurfaceGapRow>(WhereName(connection), new { Name = "inside" }));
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
