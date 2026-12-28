using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     Every write overload takes an optional <c>DbTransaction</c>, and none of them had ever
    ///     been exercised with one.
    /// </summary>
    public abstract class TransactionTestsBase(IDatabaseFixture fixture) : IAsyncLifetime
    {
        public async ValueTask InitializeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<TransactedRow>().DropTableIfExists(CancellationToken.None);
            await session.Table<TransactedRow>().CreateTable();
        }

        public async ValueTask DisposeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<TransactedRow>().DropTableIfExists(CancellationToken.None);
            GC.SuppressFinalize(this);
        }

        [Fact]
        [Exercises("IDatabaseTable`1.Insert(T, CancellationToken)")]
        public async Task A_committed_insert_is_visible_afterwards()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var id = await session.Table<TransactedRow>().NewKey();

            await using (var transaction = await connection.BeginTransactionAsync())
            {
                await fixture.Database.Use(connection, transaction).Table<TransactedRow>().Insert(new TransactedRow { Id = id, Label = "kept" }, CancellationToken.None);
                await transaction.CommitAsync();
            }

            var read = await session.Table<TransactedRow>().QueryKey(id);
            Assert.NotNull(read);
            Assert.Equal("kept", read.Label);
        }

        [Fact]
        public async Task A_rolled_back_insert_leaves_nothing_behind()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var id = await session.Table<TransactedRow>().NewKey();

            await using (var transaction = await connection.BeginTransactionAsync())
            {
                await fixture.Database.Use(connection, transaction).Table<TransactedRow>().Insert(new TransactedRow { Id = id, Label = "discarded" }, CancellationToken.None);
                await transaction.RollbackAsync();
            }

            Assert.Null(await session.Table<TransactedRow>().QueryKey(id));
        }

        [Fact]
        public async Task A_rollback_undoes_every_statement_of_the_transaction()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var first = await session.Table<TransactedRow>().NewKey();
            var second = await session.Table<TransactedRow>().NewKey();

            await using (var transaction = await connection.BeginTransactionAsync())
            {
                await fixture.Database.Use(connection, transaction).Table<TransactedRow>().Insert(new TransactedRow { Id = first, Label = "a" }, CancellationToken.None);
                await fixture.Database.Use(connection, transaction).Table<TransactedRow>().Insert(new TransactedRow { Id = second, Label = "b" }, CancellationToken.None);
                await fixture.Database.Use(connection, transaction).Table<TransactedRow>().Update(new TransactedRow { Id = first, Label = "changed" }, CancellationToken.None);
                await transaction.RollbackAsync();
            }

            Assert.Null(await session.Table<TransactedRow>().QueryKey(first));
            Assert.Null(await session.Table<TransactedRow>().QueryKey(second));
        }

        [Fact]
        public async Task A_delete_inside_a_rolled_back_transaction_does_not_remove_the_row()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var id = await session.Table<TransactedRow>().NewKey();
            await session.Table<TransactedRow>().Insert(new TransactedRow { Id = id, Label = "survivor" });

            await using (var transaction = await connection.BeginTransactionAsync())
            {
                await fixture.Database.Use(connection, transaction).Table<TransactedRow>().DeleteKey(id, CancellationToken.None);
                await transaction.RollbackAsync();
            }

            Assert.NotNull(await session.Table<TransactedRow>().QueryKey(id));
        }
    }
}
