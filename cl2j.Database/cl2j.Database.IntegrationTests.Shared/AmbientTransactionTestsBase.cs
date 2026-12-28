using System.Transactions;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     An ambient <see cref="TransactionScope"/> still works with the database: the calls made on
    ///     <c>IDatabase</c> inside it run in its transaction, and go when it is not completed. The library does
    ///     nothing for it: the driver enlists each connection the database opens. A bulk insert is not covered,
    ///     see the page on bulk insert.
    /// </summary>
    public abstract class AmbientTransactionTestsBase(IDatabaseFixture fixture) : IAsyncLifetime
    {
        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        public async ValueTask InitializeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<TransactedRow>().DropTableIfExists(Cancel);
            await session.Table<TransactedRow>().CreateTable(Cancel);
        }

        public async ValueTask DisposeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<TransactedRow>().DropTableIfExists(CancellationToken.None);
            GC.SuppressFinalize(this);
        }

        private static TransactionScope NewScope() => new(TransactionScopeOption.Required, new TransactionOptions { IsolationLevel = IsolationLevel.ReadCommitted }, TransactionScopeAsyncFlowOption.Enabled);

        [Fact]
        public async Task Calls_made_in_a_scope_that_is_not_completed_are_rolled_back()
        {
            using (var scope = NewScope())
            {
                await fixture.Database.Table<TransactedRow>().Insert(new TransactedRow { Id = "scoped-1", Label = "inside" }, Cancel);
                await fixture.Database.Table<TransactedRow>().Insert(new TransactedRow { Id = "scoped-2", Label = "inside" }, Cancel);

                //Seen from inside the scope, by another call of the database.
                Assert.Equal(2, (await fixture.Database.Table<TransactedRow>().Query(Cancel)).Count);
            }

            Assert.Empty(await fixture.Database.Table<TransactedRow>().Query(Cancel));
        }

        [Fact]
        public async Task Calls_made_in_a_scope_that_is_completed_are_kept()
        {
            using (var scope = NewScope())
            {
                await fixture.Database.Table<TransactedRow>().Insert(new TransactedRow { Id = "scoped-3", Label = "kept" }, Cancel);
                await fixture.Database.Table<TransactedRow>().UpdateColumn(new TransactedRow { Id = "scoped-3", Label = "kept" }, nameof(TransactedRow.Label), "changed", Cancel);

                scope.Complete();
            }

            Assert.Equal("changed", (await fixture.Database.Table<TransactedRow>().QueryKey("scoped-3", Cancel))!.Label);
        }

        [Fact]
        public async Task A_raw_statement_in_a_scope_that_is_not_completed_is_rolled_back()
        {
            using (var scope = NewScope())
            {
                await fixture.Database.Table<TransactedRow>().Insert(new TransactedRow { Id = "scoped-4", Label = "inside" }, Cancel);
                await fixture.Database.Execute(TestSql.Quote(fixture, "UPDATE [Transacted] SET [Label] = @label"), new { label = "raw" }, Cancel);
            }

            Assert.Empty(await fixture.Database.Table<TransactedRow>().Query(Cancel));
        }
    }
}
