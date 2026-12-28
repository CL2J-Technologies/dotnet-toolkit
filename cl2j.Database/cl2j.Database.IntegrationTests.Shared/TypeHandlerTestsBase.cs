using System.Data.Common;
using System.Globalization;
using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;
using cl2j.Database.Domain;
using cl2j.Database.Helpers;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using cl2j.Database.Keys;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     Type handlers against a real server: domain types stored through the handlers of a database
    ///     registered in a container, from CREATE TABLE to DELETE. <c>HandledOrder</c> is read by a
    ///     generated reader and <c>HandledAccount</c>, which stores an enum as text, by the run-time
    ///     one; a derived class sets <see cref="DisableGeneratedReaders"/> to run both through the latter.
    /// </summary>
    public abstract class TypeHandlerTestsBase(IDatabaseFixture fixture) : IAsyncLifetime
    {
        private ServiceProvider provider = null!;
        private IDatabase database = null!;

        protected virtual bool DisableGeneratedReaders => false;

        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        public async ValueTask InitializeAsync()
        {
            //A reader that holds handlers is cached per database, and each test builds its own, so
            //the switch applies to every read below.
            AppContext.SetSwitch(DbReaderExtensions.DisableGeneratedReadersSwitch, DisableGeneratedReaders);

            provider = Build(services => AddDomainHandlers(fixture.AddDatabase(services, null, Configure)));
            database = provider.GetRequiredService<IDatabase>();

            await using var session = await database.OpenSession();
            await session.Table<HandledOrder>().DropTableIfExists(Cancel);
            await session.Table<HandledAccount>().DropTableIfExists(Cancel);
            await session.Table<HandledOrder>().CreateTable();
            await session.Table<HandledAccount>().CreateTable();
        }

        public async ValueTask DisposeAsync()
        {
            await using (var session = await database.OpenSession())
            {
                await session.Table<HandledOrder>().DropTableIfExists(CancellationToken.None);
                await session.Table<HandledAccount>().DropTableIfExists(CancellationToken.None);
            }
            await provider.DisposeAsync();
            AppContext.SetSwitch(DbReaderExtensions.DisableGeneratedReadersSwitch, false);
            GC.SuppressFinalize(this);
        }

        [Fact]
        public async Task An_inserted_entity_gets_its_domain_identity_back_and_reads_back_through_the_handlers()
        {
            await using var session = await database.OpenSession();
            var connection = session.Connection;
            Assert.Equal(!DisableGeneratedReaders, Reader<HandledOrder>(database).IsGenerated);
            Assert.False(Reader<HandledAccount>(database).IsGenerated);
            var full = Full("full@example.com");
            var sparse = Sparse("sparse@example.com");

            await session.Table<HandledOrder>().Insert(full);
            var returned = await session.Table<HandledOrder>().Insert<OrderId>(sparse);

            Assert.True(full.Id.Value > 0);
            Assert.Equal(sparse.Id, returned);
            Assert.NotEqual(full.Id, sparse.Id);
            Assert.Equal("full@example.com", await Scalar(connection, $"SELECT [Contact] FROM [HandledOrders] WHERE [Id] = {full.Id.Value}"));
            AssertSame(full, await session.Table<HandledOrder>().QueryKey(full.Id));
            //The stored value works as a key too.
            AssertSame(sparse, await session.Table<HandledOrder>().QueryKey(sparse.Id.Value));
        }

        [Fact]
        public async Task Bulk_inserted_entities_are_found_by_parameter_by_keys_and_streamed()
        {
            await using var session = await database.OpenSession();
            HandledOrder[] inserted = [Full("a@example.com"), Sparse("b@example.com"), Full("c@example.com")];

            await session.Table<HandledOrder>().BulkInsert(inserted);

            var all = (await session.Table<HandledOrder>().Query()).OrderBy(o => o.Contact.Address, StringComparer.Ordinal).ToList();
            Assert.Equal(3, all.Count);
            for (var i = 0; i < all.Count; ++i)
            {
                inserted[i].Id = all[i].Id;
                AssertSame(inserted[i], all[i]);
            }

            AssertSame(inserted[1], Assert.Single(await session.Table<HandledOrder>().Query(new { Contact = new Email("b@example.com") })));
            AssertSame(inserted[2], Assert.Single(await session.Table<HandledOrder>().Query(new { inserted[2].Customer })));
            AssertSame(inserted[0], await session.Table<HandledOrder>().QuerySingle(new { inserted[0].Id }));

            var byKeys = await session.Table<HandledOrder>().QueryKeys(new object[] { all[0].Id, all[2].Id });
            Assert.Equal([all[0].Id, all[2].Id], byKeys.Select(o => o.Id).OrderBy(id => id.Value));

            var streamed = new List<HandledOrder>();
            await foreach (var order in session.Table<HandledOrder>().QueryStream((object?)null, Cancel))
                streamed.Add(order);
            Assert.Equal(all.Select(o => o.Id).OrderBy(id => id.Value), streamed.Select(o => o.Id).OrderBy(id => id.Value));

            await foreach (var order in database.Table<HandledOrder>().QueryStream(new { Total = new Money(0m) }, Cancel))
                AssertSame(inserted[1], order);
        }

        [Fact]
        public async Task Update_and_delete_go_through_the_handlers()
        {
            await using var session = await database.OpenSession();
            var order = Sparse("before@example.com");
            await session.Table<HandledOrder>().Insert(order);

            order.Contact = new Email("after@example.com");
            order.Backup = new Email("backup@example.com");
            order.Total = new Money(7.25m);
            order.Discount = new Money(1m);
            order.Referrer = new CustomerId(Guid.NewGuid());
            order.Parent = new OrderId(7);
            await session.Table<HandledOrder>().Update(order);
            AssertSame(order, await session.Table<HandledOrder>().QueryKey(order.Id));

            order.Total = new Money(99.5m);
            await session.Table<HandledOrder>().UpdateColumn(order, nameof(HandledOrder.Total), order.Total);
            order.Discount = null;
            await session.Table<HandledOrder>().UpdateColumn(order, nameof(HandledOrder.Discount), order.Discount);
            AssertSame(order, await session.Table<HandledOrder>().QueryKey(order.Id));

            await session.Table<HandledOrder>().DeleteKey(order.Id);
            Assert.Null(await session.Table<HandledOrder>().QueryKey(order.Id));

            var other = Full("other@example.com");
            await session.Table<HandledOrder>().Insert(other);
            await session.Table<HandledOrder>().Delete(other);
            Assert.Empty(await session.Table<HandledOrder>().Query());
        }

        [Fact]
        public async Task An_enum_stored_as_text_and_a_guid_stored_key_round_trip()
        {
            await using var session = await database.OpenSession();
            var connection = session.Connection;
            var first = new HandledAccount { Id = new CustomerId(Guid.NewGuid()), Priority = Priority.High };
            var second = new HandledAccount { Id = new CustomerId(Guid.NewGuid()), Priority = Priority.Low, Previous = Priority.Normal };

            await session.Table<HandledAccount>().Insert(first);
            await session.Table<HandledAccount>().BulkInsert([second]);

            Assert.Equal("High", await Scalar(connection, "SELECT [Priority] FROM [HandledAccounts] WHERE [Previous] IS NULL"));
            AssertSame(first, await session.Table<HandledAccount>().QueryKey(first.Id));
            AssertSame(second, Assert.Single(await session.Table<HandledAccount>().Query(new { Priority = Priority.Low })));
            Assert.Equal(2, (await session.Table<HandledAccount>().QueryKeys(new object[] { first.Id, second.Id })).Count);

            first.Priority = Priority.Normal;
            first.Previous = Priority.High;
            await session.Table<HandledAccount>().Update(first);
            await foreach (var account in session.Table<HandledAccount>().QueryStream(new { first.Id }, Cancel))
                AssertSame(first, account);

            await session.Table<HandledAccount>().Delete(first);
            AssertSame(second, Assert.Single(await session.Table<HandledAccount>().Query()));
        }

        [Fact]
        public async Task Two_named_databases_each_read_and_write_through_their_own_handler()
        {
            await using var two = Build(services =>
            {
                AddDomainHandlers(fixture.AddDatabase(services, "plain", Configure));
                fixture.AddDatabase(services, "tagged", Configure)
                    .AddTypeHandler<Email, string>(e => "tag:" + e.Address, s => new Email(s.StartsWith("tag:", StringComparison.Ordinal) ? s[4..] : s))
                    .AddTypeHandler(new MoneyHandler())
                    .AddTypeHandler(new OrderIdHandler())
                    .AddTypeHandler(new CustomerIdHandler());
            });
            var plain = two.GetRequiredKeyedService<IDatabase>("plain");
            var tagged = two.GetRequiredKeyedService<IDatabase>("tagged");

            var fromPlain = Full("plain@example.com");
            await plain.Table<HandledOrder>().Insert(fromPlain);
            var fromTagged = Full("tagged@example.com");
            await tagged.Table<HandledOrder>().Insert(fromTagged);
            await using var session = await tagged.OpenSession();
            var connection = session.Connection;
            await session.Table<HandledOrder>().BulkInsert([Sparse("bulk@example.com")]);

            Assert.Equal("plain@example.com", await Scalar(connection, $"SELECT [Contact] FROM [HandledOrders] WHERE [Id] = {fromPlain.Id.Value}"));
            Assert.Equal("tag:tagged@example.com", await Scalar(connection, $"SELECT [Contact] FROM [HandledOrders] WHERE [Id] = {fromTagged.Id.Value}"));
            AssertSame(fromTagged, await tagged.Table<HandledOrder>().QuerySingle(new { Contact = new Email("tagged@example.com") }));
            Assert.Single(await tagged.Table<HandledOrder>().Query(new { Contact = new Email("bulk@example.com") }));
            Assert.Equal(new Email("tag:tagged@example.com"), (await plain.Table<HandledOrder>().QuerySingle(new { fromTagged.Id }))!.Contact);
            //The first database again, after the second has read the same type.
            AssertSame(fromPlain, await plain.Table<HandledOrder>().QuerySingle(new { fromPlain.Id }));
        }

        private void Configure(DatabaseOptions options) => options.ConnectionString = fixture.ConnectionString;

        private static ServiceProvider Build(Action<IServiceCollection> register)
        {
            var services = new ServiceCollection();
            register(services);
            return services.BuildServiceProvider();
        }

        private static void AddDomainHandlers(IDatabaseBuilder builder)
            => builder
                .AddTypeHandler(new EmailHandler())
                .AddTypeHandler(new MoneyHandler())
                .AddTypeHandler(new OrderIdHandler())
                .AddTypeHandler(new CustomerIdHandler())
                .AddTypeHandler(new PriorityAsTextHandler());

        private static DbRowReader<T> Reader<T>(IDatabase source)
        {
            var formatter = ((BaseDatabase)source).CommandBuilder!.DatabaseFormatter;
            return DbReaderExtensions.GetRowReader<T>(TableDescriptorFactory.Create(typeof(T), formatter));
        }

        //Raw SQL: what the column holds, past every handler.
        private async Task<string?> Scalar(DbConnection connection, string sql)
        {
            if (connection.State != System.Data.ConnectionState.Open)
                await connection.OpenAsync(Cancel);
            await using var command = connection.CreateCommand();
            command.CommandText = TestSql.Quote(fixture, sql);
            return Convert.ToString(await command.ExecuteScalarAsync(Cancel), CultureInfo.InvariantCulture);
        }

        private static HandledOrder Full(string contact) => new()
        {
            Contact = new Email(contact),
            Backup = new Email("backup." + contact),
            Total = new Money(1234.56m),
            Discount = new Money(0.5m),
            Customer = new CustomerId(Guid.NewGuid()),
            Referrer = new CustomerId(Guid.NewGuid()),
            Parent = new OrderId(42),
        };

        //Every nullable column left null.
        private static HandledOrder Sparse(string contact) => new()
        {
            Contact = new Email(contact),
            Customer = new CustomerId(Guid.NewGuid()),
        };

        private static void AssertSame(HandledOrder expected, HandledOrder? actual)
        {
            Assert.NotNull(actual);
            Assert.Equal(Values(expected), Values(actual));
        }

        private static object?[] Values(HandledOrder o)
            => [o.Id, o.Contact, o.Backup, o.Total, o.Discount, o.Customer, o.Referrer, o.Parent];

        private static void AssertSame(HandledAccount expected, HandledAccount? actual)
        {
            Assert.NotNull(actual);
            Assert.Equal([expected.Id, expected.Priority, expected.Previous], new object?[] { actual.Id, actual.Priority, actual.Previous });
        }
    }

    [Table("HandledOrders")]
    public sealed class HandledOrder
    {
        public OrderId Id { get; set; }

        [Column(Required = true, Length = 100)]
        public Email Contact { get; set; } = null!;

        [Column(Length = 100)]
        public Email? Backup { get; set; }

        [Column(Length = 18, Decimals = 2)]
        public Money Total { get; set; }

        [Column(Length = 18, Decimals = 2)]
        public Money? Discount { get; set; }

        public CustomerId Customer { get; set; }

        public CustomerId? Referrer { get; set; }

        public OrderId? Parent { get; set; }
    }

    [Table("HandledAccounts")]
    public sealed class HandledAccount
    {
        [Column(IsKey = true, KeySource = KeySource.Caller)]
        public CustomerId Id { get; set; }

        [Column(Length = 10)]
        public Priority Priority { get; set; }

        [Column(Length = 10)]
        public Priority? Previous { get; set; }
    }
}
