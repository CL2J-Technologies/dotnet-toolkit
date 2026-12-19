using System.Data.Common;
using System.Globalization;
using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;
using cl2j.Database.Domain;
using cl2j.Database.Helpers;
using cl2j.Database.TypeHandlers;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     Type mappers against a real server: one that only names column types, one that extends the
    ///     mapper of the provider and one that replaces it, from CREATE TABLE to DELETE. A derived
    ///     class sets <see cref="DisableGeneratedReaders"/> to read everything with the run-time reader.
    ///     Every column type named here means the same on the three providers.
    /// </summary>
    public abstract class TypeMapperTestsBase(IDatabaseFixture fixture) : IAsyncLifetime
    {
        protected virtual bool DisableGeneratedReaders => false;

        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        public async ValueTask InitializeAsync()
        {
            AppContext.SetSwitch(DbReaderExtensions.DisableGeneratedReadersSwitch, DisableGeneratedReaders);
            await Drop(Cancel);
        }

        public async ValueTask DisposeAsync()
        {
            await Drop(CancellationToken.None);
            AppContext.SetSwitch(DbReaderExtensions.DisableGeneratedReadersSwitch, false);
            GC.SuppressFinalize(this);
        }

        [Fact]
        public async Task A_mapper_that_only_names_column_types_keeps_the_generated_reader()
        {
            await using var provider = Build(b => b.AddTypeHandler(new EmailHandler()).UseTypeMapper(ours => new Days(ours)));
            await using var session = await Create<MappedPaper>(provider);
            var connection = session.Connection;

            Assert.Equal(!DisableGeneratedReaders, Reader<MappedPaper>(provider.GetRequiredService<IDatabase>()).IsGenerated);
            await RoundTrip(session);
        }

        [Fact]
        public async Task An_extended_mapper_gives_one_property_a_handler_and_keeps_the_rest()
        {
            var yes = new Flag("Y", "N");
            await using var provider = Build(b => b.AddTypeHandler(new EmailHandler()).UseTypeMapper(ours => new Extended(ours, yes)));
            await using var session = await Create<MappedPaper>(provider);
            var connection = session.Connection;

            Assert.False(Reader<MappedPaper>(provider.GetRequiredService<IDatabase>()).IsGenerated);
            await RoundTrip(session);
            await session.Table<MappedPaper>().Insert(Paper("first", true));
            Assert.Equal("Y", await Scalar(connection, "SELECT [Active] FROM [MappedPapers] WHERE [Id] = 'first'"));
        }

        [Fact]
        public async Task A_replaced_mapper_decides_every_column()
        {
            await using var provider = Build(b => b.UseTypeMapper(_ => new Replacement()));
            await using var session = await Create<MappedPaper>(provider);
            var connection = session.Connection;

            await RoundTrip(session);
            await session.Table<MappedPaper>().BulkInsert([Paper("first", true)]);
            Assert.Equal("Y",await Scalar(connection, "SELECT [Active] FROM [MappedPapers] WHERE [Id] = 'first'"));
            Assert.Equal("Y", await Scalar(connection, "SELECT [Archived] FROM [MappedPapers] WHERE [Id] = 'first'"));
        }

        [Fact]
        public async Task Two_databases_map_one_entity_each_their_own_way()
        {
            var services = new ServiceCollection();
            fixture.AddDatabase(services, "yes", Configure)
                .AddTypeHandler(new EmailHandler())
                .UseTypeMapper(ours => new Extended(ours, new Flag("Y", "N")));
            fixture.AddDatabase(services, "oui", Configure)
                .AddTypeHandler(new EmailHandler())
                .UseTypeMapper(ours => new Extended(ours, new Flag("O", "N")));
            await using var provider = services.BuildServiceProvider();
            var yes = provider.GetRequiredKeyedService<IDatabase>("yes");
            var oui = provider.GetRequiredKeyedService<IDatabase>("oui");
            await using var connectionSession = await yes.OpenSession();
            var connection = connectionSession.Connection;
            await connectionSession.Table<MappedPaper>().CreateTable();

            await yes.Table<MappedPaper>().Insert(Paper("first", true));
            await oui.Table<MappedPaper>().Insert(Paper("second", true));
            await using var otherSession = await oui.OpenSession();
            await otherSession.Table<MappedPaper>().BulkInsert([Paper("third", true)]);

            Assert.Equal("Y", await Scalar(connection, "SELECT [Active] FROM [MappedPapers] WHERE [Id] = 'first'"));
            Assert.Equal("O", await Scalar(connection, "SELECT [Active] FROM [MappedPapers] WHERE [Id] = 'second'"));
            Assert.Equal("O", await Scalar(connection, "SELECT [Active] FROM [MappedPapers] WHERE [Id] = 'third'"));
            Assert.True((await yes.Table<MappedPaper>().QuerySingle(new { Id = "first" }))!.Active);
            Assert.True((await oui.Table<MappedPaper>().QuerySingle(new { Id = "second" }))!.Active);
            //The first database again, after the second has read the same type.
            Assert.Equal("first", Assert.Single(await yes.Table<MappedPaper>().Query(new { Active = true })).Id);
        }

        [Fact]
        public async Task Handlers_that_only_a_mapper_gives_serve_the_identity_too()
        {
            await using var provider = Build(b => b.UseTypeMapper(ours => new Domain(ours)));
            await using var session = await Create<HandledOrder>(provider);
            var connection = session.Connection;
            var order = new HandledOrder { Contact = new Email("a@example.com"), Total = new Money(12.5m), Customer = new CustomerId(Guid.NewGuid()), Parent = new OrderId(3) };

            var returned = await session.Table<HandledOrder>().Insert<OrderId>(order);
            await session.Table<HandledOrder>().BulkInsert([new HandledOrder { Contact = new Email("b@example.com"), Customer = new CustomerId(Guid.NewGuid()) }]);

            Assert.True(returned.Value > 0);
            Assert.Equal(returned, order.Id);
            var found = await session.Table<HandledOrder>().QueryKey(returned);
            Assert.Equal((order.Contact, order.Total, order.Customer, order.Parent), (found!.Contact, found.Total, found.Customer, found.Parent));
            Assert.Equal("b@example.com", Assert.Single(await session.Table<HandledOrder>().Query(new { Contact = new Email("b@example.com") })).Contact.Address);
        }

        private static async Task RoundTrip(IDatabaseSession session)
        {
            var first = Paper("first", true);
            var second = Paper("second", false);
            await session.Table<MappedPaper>().Insert(first);
            await session.Table<MappedPaper>().BulkInsert([second]);

            //The column is a date, so the time of day is gone.
            AssertSame(first, await session.Table<MappedPaper>().QueryKey("first"));
            AssertSame(second, Assert.Single(await session.Table<MappedPaper>().Query(new { Active = false })));
            Assert.Equal(2, (await session.Table<MappedPaper>().Query(new { Day = first.Day.Date })).Count);

            first.Active = false;
            first.Title = null;
            first.Contact = null;
            first.Day = new DateTime(2027, 6, 5);
            await session.Table<MappedPaper>().Update(first);
            AssertSame(first, await session.Table<MappedPaper>().QuerySingle(new { first.Id }));

            await session.Table<MappedPaper>().UpdateColumn(first, nameof(MappedPaper.Active), true);
            first.Active = true;
            var streamed = new List<MappedPaper>();
            await foreach (var paper in session.Table<MappedPaper>().QueryStream(new { first.Id }, Cancel))
                streamed.Add(paper);
            AssertSame(first, Assert.Single(streamed));

            await session.Table<MappedPaper>().Delete(second);
            await session.Table<MappedPaper>().DeleteKey("first");
            Assert.Empty(await session.Table<MappedPaper>().Query());
        }

        private static MappedPaper Paper(string id, bool flag) => new()
        {
            Id = id,
            Day = new DateTime(2026, 3, 4, 13, 30, 0),
            Active = flag,
            Archived = flag,
            Title = "title of " + id,
            Total = 1234.56m,
            Contact = new Email(id + "@example.com"),
        };

        private static void AssertSame(MappedPaper expected, MappedPaper? actual)
        {
            Assert.NotNull(actual);
            Assert.Equal(
                [expected.Id, expected.Day.Date, expected.Active, expected.Archived, expected.Title, expected.Total, expected.Contact],
                new object?[] { actual.Id, actual.Day, actual.Active, actual.Archived, actual.Title, actual.Total, actual.Contact });
        }

        private void Configure(DatabaseOptions options) => options.ConnectionString = fixture.ConnectionString;

        private ServiceProvider Build(Action<IDatabaseBuilder> configure)
        {
            var services = new ServiceCollection();
            configure(fixture.AddDatabase(services, null, Configure));
            return services.BuildServiceProvider();
        }

        private static async Task<IDatabaseSession> Create<T>(ServiceProvider provider)
        {
            var session = await provider.GetRequiredService<IDatabase>().OpenSession();
            await session.Table<T>().CreateTable();
            return session;
        }

        private async Task Drop(CancellationToken cancellationToken)
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<MappedPaper>().DropTableIfExists(cancellationToken);
            await session.Table<HandledOrder>().DropTableIfExists(cancellationToken);
        }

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

        private sealed class Flag(string yes, string no) : TypeHandler<bool, string>
        {
            public override string ToStored(bool value) => value ? yes : no;

            public override bool FromStored(string value) => value == yes;
        }

        private class Days(TypeMapper inner) : DelegatingTypeMapper(inner)
        {
            public override string? GetColumnType(ColumnDescriptor column)
                => column.Name == nameof(MappedPaper.Day) ? "date" : base.GetColumnType(column);
        }

        private sealed class Extended(TypeMapper inner, TypeHandler flag) : Days(inner)
        {
            public override TypeHandler? GetHandler(ColumnDescriptor column)
                => column.Name == nameof(MappedPaper.Active) ? flag : base.GetHandler(column);

            public override string? GetColumnType(ColumnDescriptor column)
                => column.Name == nameof(MappedPaper.Active) ? "char(1)" : base.GetColumnType(column);
        }

        private sealed class Replacement : TypeMapper
        {
            private readonly Flag flag = new("Y", "N");
            private readonly EmailHandler email = new();

            public override TypeHandler? GetHandler(ColumnDescriptor column) => column.Name switch
            {
                nameof(MappedPaper.Active) or nameof(MappedPaper.Archived) => flag,
                nameof(MappedPaper.Contact) => email,
                _ => null,
            };

            public override string? GetColumnType(ColumnDescriptor column) => column.Name switch
            {
                nameof(MappedPaper.Id) or nameof(MappedPaper.Title) => "varchar(40)",
                nameof(MappedPaper.Day) => "date",
                nameof(MappedPaper.Active) or nameof(MappedPaper.Archived) => "char(1)",
                nameof(MappedPaper.Total) => "decimal(18,2)",
                nameof(MappedPaper.Contact) => "varchar(100)",
                _ => null,
            };
        }

        private sealed class Domain(TypeMapper inner) : DelegatingTypeMapper(inner)
        {
            private readonly TypeHandler[] handlers = [new EmailHandler(), new MoneyHandler(), new OrderIdHandler(), new CustomerIdHandler()];

            public override TypeHandler? GetHandler(ColumnDescriptor column)
            {
                var type = Nullable.GetUnderlyingType(column.Property.PropertyType) ?? column.Property.PropertyType;
                return Array.Find(handlers, h => h.ClrType == type) ?? base.GetHandler(column);
            }
        }
    }

    [Table("MappedPapers")]
    public sealed class MappedPaper
    {
        [Column(IsKey = true, Length = 40)]
        public string Id { get; set; } = string.Empty;

        //Required, so read with GetDateTime: Npgsql hands a date to GetValue as a DateOnly, which
        //an optional DateTime does not take, with a mapper or with a TypeName.
        [Column(Required = true)]
        public DateTime Day { get; set; }

        public bool Active { get; set; }

        public bool Archived { get; set; }

        [Column(Length = 40)]
        public string? Title { get; set; }

        [Column(Length = 18, Decimals = 2)]
        public decimal Total { get; set; }

        [Column(Length = 100)]
        public Email? Contact { get; set; }
    }
}
