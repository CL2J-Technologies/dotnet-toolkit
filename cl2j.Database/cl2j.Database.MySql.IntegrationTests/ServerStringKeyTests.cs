using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cl2j.Database.MySql.IntegrationTests
{
    /// <summary>
    ///     A provider whose server fills in a string key with a column default, and says nothing else:
    ///     no insert takes the key back from <c>LAST_INSERT_ID()</c>.
    /// </summary>
    [Collection(MySqlTestGroup.Name)]
    public class ServerStringKeyTests(MySqlFixture fixture) : IAsyncLifetime
    {
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        private sealed class SuppliesStrings : MySqlCommandBuilder
        {
            protected override bool IsServerSuppliedType(Type storedType)
                => storedType == typeof(string) || base.IsServerSuppliedType(storedType);
        }

        [Table("ServerStringKey")]
        private sealed class Voucher
        {
            [Column(Key = KeyType.Key, Length = 36)]
            public string Id { get; set; } = string.Empty;

            public int Position { get; set; }
        }

        private ServiceProvider provider = null!;
        private IDatabase database = null!;

        public async ValueTask InitializeAsync()
        {
            var services = new ServiceCollection();
            services.AddMySqlDatabase(o => o.ConnectionString = fixture.ConnectionString, _ => new SuppliesStrings());
            provider = services.BuildServiceProvider();
            database = provider.GetRequiredService<IDatabase>();

            await database.Table<Voucher>().DropTableIfExists(Token);
            await database.Table<Voucher>().CreateTable(Token);
        }

        public async ValueTask DisposeAsync()
        {
            await database.Table<Voucher>().DropTableIfExists(CancellationToken.None);
            await provider.DisposeAsync();
            GC.SuppressFinalize(this);
        }

        [Fact]
        public async Task Every_insert_leaves_the_key_of_the_item_as_it_was_and_the_server_fills_in_the_column()
        {
            var inserted = new Voucher { Id = "mine", Position = 1 };
            var asked = new Voucher { Id = "mine", Position = 2 };
            var bulk = new Voucher { Id = "mine", Position = 3 };

            await database.Table<Voucher>().Insert(inserted, Token);
            await using var session = await database.OpenSession(Token);
            var returned = await session.Table<Voucher>().Insert<string>(asked, Token);
            await database.Table<Voucher>().BulkInsert([bulk], Token);

            Assert.Equal(["mine", "mine", "mine"], new[] { inserted.Id, asked.Id, bulk.Id });
            Assert.Null(returned);
            var stored = await database.Table<Voucher>().Query(Token);
            Assert.Equal([1, 2, 3], stored.Select(v => v.Position).Order());
            Assert.All(stored, v => Assert.True(Guid.TryParse(v.Id, out _), v.Id));
        }
    }
}
