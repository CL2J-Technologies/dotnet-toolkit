using cl2j.Database.DataAnnotations;
using cl2j.Database.Keys;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     An entity whose only column is a key the server supplies: there is nothing to write, so
    ///     each item is a row made of its defaults. <c>Insert</c> and <c>BulkInsert</c> store one row
    ///     for each item on every provider, and the server's values are the identities (issue #212).
    /// </summary>
    public abstract class IdentityOnlyTestsBase(IDatabaseFixture fixture) : IAsyncLifetime
    {
        //Past the 1000-statement batch the defaults insert sends at a time, with a remainder.
        private const int ManyRows = 2500;

        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        public async ValueTask InitializeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<IdentityOnlyRow>().DropTableIfExists(CancellationToken.None);
            await session.Table<IdentityOnlyRow>().CreateTable(Cancel);
        }

        public async ValueTask DisposeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<IdentityOnlyRow>().DropTableIfExists(CancellationToken.None);
            GC.SuppressFinalize(this);
        }

        [Fact]
        public async Task Insert_stores_a_row_and_reads_its_identity_back()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var item = new IdentityOnlyRow();

            await session.Table<IdentityOnlyRow>().Insert(item, Cancel);

            Assert.NotEqual(0, item.Id);
            var stored = await session.Table<IdentityOnlyRow>().Query(Cancel);
            Assert.Equal([item.Id], stored.Select(r => r.Id));
        }

        [Fact]
        public async Task Bulk_insert_stores_one_row_for_each_item_with_its_own_identity()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            await session.Table<IdentityOnlyRow>().BulkInsert([new IdentityOnlyRow(), new IdentityOnlyRow(), new IdentityOnlyRow()], Cancel);

            var stored = await session.Table<IdentityOnlyRow>().Query(Cancel);
            Assert.Equal(3, stored.Count);
            Assert.Equal(3, stored.Select(r => r.Id).Distinct().Count());
            Assert.DoesNotContain(stored, r => r.Id == 0);
        }

        [Fact]
        public async Task Bulk_insert_stores_every_item_of_a_source_longer_than_one_statement()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            //A lazy source: the items are counted as they come, none is kept.
            await session.Table<IdentityOnlyRow>().BulkInsert(Enumerable.Range(0, ManyRows).Select(_ => new IdentityOnlyRow()), Cancel);

            var stored = await session.Table<IdentityOnlyRow>().Query(Cancel);
            Assert.Equal(ManyRows, stored.Count);
            Assert.Equal(ManyRows, stored.Select(r => r.Id).Distinct().Count());
        }

        [Fact]
        public async Task Bulk_insert_of_no_item_stores_nothing()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            await session.Table<IdentityOnlyRow>().BulkInsert([], Cancel);

            Assert.Empty(await session.Table<IdentityOnlyRow>().Query(Cancel));
        }

        [Fact]
        public async Task Bulk_insert_in_a_transaction_that_rolls_back_stores_nothing()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            await using (var transaction = await connection.BeginTransactionAsync(Cancel))
            {
                await fixture.Database.Use(connection, transaction).Table<IdentityOnlyRow>().BulkInsert([new IdentityOnlyRow(), new IdentityOnlyRow()], Cancel);
                await transaction.RollbackAsync(Cancel);
            }

            Assert.Empty(await session.Table<IdentityOnlyRow>().Query(Cancel));
        }

        [Fact]
        public async Task A_source_that_fails_stores_nothing()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            await Assert.ThrowsAsync<InvalidOperationException>(() => session.Table<IdentityOnlyRow>().BulkInsert(Failing(), Cancel));

            Assert.Empty(await session.Table<IdentityOnlyRow>().Query(Cancel));

            static IEnumerable<IdentityOnlyRow> Failing()
            {
                yield return new IdentityOnlyRow();
                throw new InvalidOperationException("The source failed.");
            }
        }
    }

    [Table("IdentityOnly")]
    public sealed class IdentityOnlyRow
    {
        [Column(KeySource = KeySource.Server)]
        public int Id { get; set; }
    }
}
