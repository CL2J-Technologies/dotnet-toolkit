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

            await using var connection = await database.CreateConnection();
            await connection.DropTableIfExists(typeof(HandledOrder), Cancel);
            await connection.DropTableIfExists(typeof(HandledAccount), Cancel);
            await connection.CreateTable<HandledOrder>();
            await connection.CreateTable<HandledAccount>();
        }

        public async ValueTask DisposeAsync()
        {
            await using (var connection = await database.CreateConnection())
            {
                await connection.DropTableIfExists(typeof(HandledOrder), CancellationToken.None);
                await connection.DropTableIfExists(typeof(HandledAccount), CancellationToken.None);
            }
            await provider.DisposeAsync();
            AppContext.SetSwitch(DbReaderExtensions.DisableGeneratedReadersSwitch, false);
            GC.SuppressFinalize(this);
        }

        [Fact]
        public async Task An_inserted_entity_gets_its_domain_identity_back_and_reads_back_through_the_handlers()
        {
            await using var connection = await database.CreateConnection();
            Assert.Equal(!DisableGeneratedReaders, Reader<HandledOrder>(connection).IsGenerated);
            Assert.False(Reader<HandledAccount>(connection).IsGenerated);
            var full = Full("full@example.com");
            var sparse = Sparse("sparse@example.com");

            await connection.Insert(full);
            var returned = await connection.Insert<HandledOrder, OrderId>(sparse);

            Assert.True(full.Id.Value > 0);
            Assert.Equal(sparse.Id, returned);
            Assert.NotEqual(full.Id, sparse.Id);
            Assert.Equal("full@example.com", await Scalar(connection, $"SELECT [Contact] FROM [HandledOrders] WHERE [Id] = {full.Id.Value}"));
            AssertSame(full, await connection.QueryKey<HandledOrder>(full.Id));
            //The stored value works as a key too.
            AssertSame(sparse, await connection.QueryKey<HandledOrder>(sparse.Id.Value));
        }

        [Fact]
        public async Task Bulk_inserted_entities_are_found_by_parameter_by_keys_and_streamed()
        {
            await using var connection = await database.CreateConnection();
            HandledOrder[] inserted = [Full("a@example.com"), Sparse("b@example.com"), Full("c@example.com")];

            await connection.BulkInsert(inserted);

            var all = (await connection.Query<HandledOrder>()).OrderBy(o => o.Contact.Address, StringComparer.Ordinal).ToList();
            Assert.Equal(3, all.Count);
            for (var i = 0; i < all.Count; ++i)
            {
                inserted[i].Id = all[i].Id;
                AssertSame(inserted[i], all[i]);
            }

            AssertSame(inserted[1], Assert.Single(await connection.Query<HandledOrder>(new { Contact = new Email("b@example.com") })));
            AssertSame(inserted[2], Assert.Single(await connection.Query<HandledOrder>(new { inserted[2].Customer })));
            AssertSame(inserted[0], await connection.QuerySingle<HandledOrder>(new { inserted[0].Id }));

            var byKeys = await connection.QueryKeys<HandledOrder>(new object[] { all[0].Id, all[2].Id });
            Assert.Equal([all[0].Id, all[2].Id], byKeys.Select(o => o.Id).OrderBy(id => id.Value));

            var streamed = new List<HandledOrder>();
            await foreach (var order in connection.QueryStream<HandledOrder>((object?)null, Cancel))
                streamed.Add(order);
            Assert.Equal(all.Select(o => o.Id).OrderBy(id => id.Value), streamed.Select(o => o.Id).OrderBy(id => id.Value));

            await foreach (var order in database.QueryStream<HandledOrder>(new { Total = new Money(0m) }, Cancel))
                AssertSame(inserted[1], order);
        }

        [Fact]
        public async Task Update_and_delete_go_through_the_handlers()
        {
            await using var connection = await database.CreateConnection();
            var order = Sparse("before@example.com");
            await connection.Insert(order);

            order.Contact = new Email("after@example.com");
            order.Backup = new Email("backup@example.com");
            order.Total = new Money(7.25m);
            order.Discount = new Money(1m);
            order.Referrer = new CustomerId(Guid.NewGuid());
            order.Parent = new OrderId(7);
            await connection.Update(order);
            AssertSame(order, await connection.QueryKey<HandledOrder>(order.Id));

            order.Total = new Money(99.5m);
            await connection.UpdateColumn(order, nameof(HandledOrder.Total), order.Total);
            order.Discount = null;
            await connection.UpdateColumn(order, nameof(HandledOrder.Discount), order.Discount);
            AssertSame(order, await connection.QueryKey<HandledOrder>(order.Id));

            await connection.DeleteKey<HandledOrder>(order.Id);
            Assert.Null(await connection.QueryKey<HandledOrder>(order.Id));

            var other = Full("other@example.com");
            await connection.Insert(other);
            await connection.Delete(other);
            Assert.Empty(await connection.Query<HandledOrder>());
        }

        [Fact]
        public async Task An_enum_stored_as_text_and_a_guid_stored_key_round_trip()
        {
            await using var connection = await database.CreateConnection();
            var first = new HandledAccount { Id = new CustomerId(Guid.NewGuid()), Priority = Priority.High };
            var second = new HandledAccount { Id = new CustomerId(Guid.NewGuid()), Priority = Priority.Low, Previous = Priority.Normal };

            await connection.Insert(first);
            await connection.BulkInsert([second]);

            Assert.Equal("High", await Scalar(connection, "SELECT [Priority] FROM [HandledAccounts] WHERE [Previous] IS NULL"));
            AssertSame(first, await connection.QueryKey<HandledAccount>(first.Id));
            AssertSame(second, Assert.Single(await connection.Query<HandledAccount>(new { Priority = Priority.Low })));
            Assert.Equal(2, (await connection.QueryKeys<HandledAccount>(new object[] { first.Id, second.Id })).Count);

            first.Priority = Priority.Normal;
            first.Previous = Priority.High;
            await connection.Update(first);
            await foreach (var account in connection.QueryStream<HandledAccount>(new { first.Id }, Cancel))
                AssertSame(first, account);

            await connection.Delete(first);
            AssertSame(second, Assert.Single(await connection.Query<HandledAccount>()));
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

            var fromPlain = await plain.Insert(Full("plain@example.com"));
            var fromTagged = await tagged.Insert(Full("tagged@example.com"));
            await using var connection = await tagged.CreateConnection();
            await connection.BulkInsert([Sparse("bulk@example.com")]);

            Assert.Equal("plain@example.com", await Scalar(connection, $"SELECT [Contact] FROM [HandledOrders] WHERE [Id] = {fromPlain.Id.Value}"));
            Assert.Equal("tag:tagged@example.com", await Scalar(connection, $"SELECT [Contact] FROM [HandledOrders] WHERE [Id] = {fromTagged.Id.Value}"));
            AssertSame(fromTagged, await tagged.QuerySingle<HandledOrder>(new { Contact = new Email("tagged@example.com") }));
            Assert.Single(await tagged.Query<HandledOrder>(new { Contact = new Email("bulk@example.com") }));
            Assert.Equal(new Email("tag:tagged@example.com"), (await plain.QuerySingle<HandledOrder>(new { fromTagged.Id }))!.Contact);
            //The first database again, after the second has read the same type.
            AssertSame(fromPlain, await plain.QuerySingle<HandledOrder>(new { fromPlain.Id }));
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

        private static DbRowReader<T> Reader<T>(DbConnection connection)
        {
            var formatter = CommandBuilderFactory.GetCommandBuilder(connection).DatabaseFormatter;
            return DbReaderExtensions.GetRowReader<T>(TableDescriptorFactory.Create(typeof(T), formatter));
        }

        //Raw SQL: what the column holds, past every handler.
        private static async Task<string?> Scalar(DbConnection connection, string sql)
        {
            if (connection.State != System.Data.ConnectionState.Open)
                await connection.OpenAsync(Cancel);
            await using var command = connection.CreateCommand();
            command.CommandText = TestSql.Quote(connection, sql);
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
        [Column(Key = KeyType.SelfGeneratedKey)]
        public CustomerId Id { get; set; }

        [Column(Length = 10)]
        public Priority Priority { get; set; }

        [Column(Length = 10)]
        public Priority? Previous { get; set; }
    }
}
