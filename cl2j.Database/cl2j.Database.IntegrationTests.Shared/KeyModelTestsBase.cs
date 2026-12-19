using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;
using cl2j.Database.Domain;
using cl2j.Database.Keys;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     Keys of any type, with the value supplied by the server, a key generator or the caller,
    ///     against a real server: every value is read back. The database is registered in a container,
    ///     which holds the generator of <see cref="KmLongRow"/>, made with a start value only the
    ///     container knows: the key of that entity names it in code
    ///     (<c>Entity&lt;T&gt;().Key(...).Generated&lt;TGenerator&gt;()</c>), the only way to take a
    ///     generator from the service provider of the database. The database also has the handler
    ///     of <see cref="CustomerId"/>.
    /// </summary>
    public abstract class KeyModelTestsBase(IDatabaseFixture fixture) : IAsyncLifetime
    {
        private const long FirstLong = 1000;

        private static readonly TestTable[] Tables =
        [
            TestTable.Of<KmGuidRow>(), TestTable.Of<KmLongRow>(), TestTable.Of<KmTypedRow>(), TestTable.Of<KmCompositeRow>(), TestTable.Of<KmServerLongRow>(), TestTable.Of<KmCallerIntRow>(),
            TestTable.Of<KmCallerSourceIntRow>()
        ];

        private ServiceProvider provider = null!;
        private IDatabase database = null!;

        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        public async ValueTask InitializeAsync()
        {
            var services = new ServiceCollection();
            fixture.AddDatabase(services, null, o => o.ConnectionString = fixture.ConnectionString)
                .AddTypeHandler(new CustomerIdHandler())
                .Entity<KmLongRow>(e => e.Key(o => o.Id).Generated<IncreasingLongKeyGenerator>());
            services.AddSingleton(new IncreasingLongKeyGenerator(FirstLong));
            provider = services.BuildServiceProvider();
            database = provider.GetRequiredService<IDatabase>();

            await using var session = await database.OpenSession();
            foreach (var table in Tables)
            {
                await table.DropIfExists(session, Cancel);
                await table.Create(session, Cancel);
            }
        }

        public async ValueTask DisposeAsync()
        {
            await using (var session = await database.OpenSession())
            {
                foreach (var table in Tables)
                    await table.DropIfExists(session, CancellationToken.None);
            }
            await provider.DisposeAsync();
            GC.SuppressFinalize(this);
        }

        [Fact]
        public async Task A_Guid_v7_key_generated_by_the_application_is_inserted_and_found()
        {
            await using var session = await database.OpenSession();
            var row = new KmGuidRow { Label = "guid" };

            await session.Table<KmGuidRow>().Insert(row, Cancel);

            Assert.Equal(7, row.Id.Version);
            Assert.Equal("guid", (await session.Table<KmGuidRow>().QueryKey(row.Id, Cancel))!.Label);
        }

        [Fact]
        public async Task A_long_key_from_a_custom_generator_is_inserted_and_found()
        {
            await using var session = await database.OpenSession();
            var first = new KmLongRow { Label = "first" };
            var second = new KmLongRow { Label = "second" };

            await session.Table<KmLongRow>().Insert(first, Cancel);
            await session.Table<KmLongRow>().Insert(second, Cancel);

            Assert.Equal(FirstLong + 1, first.Id);
            Assert.Equal(FirstLong + 2, second.Id);
            Assert.Equal("first", (await session.Table<KmLongRow>().QueryKey(first.Id, Cancel))!.Label);
            Assert.Equal("second", (await session.Table<KmLongRow>().QueryKey(second.Id, Cancel))!.Label);
        }

        [Fact]
        public async Task A_typed_id_generated_through_its_type_handler_round_trips()
        {
            await using var session = await database.OpenSession();
            var row = new KmTypedRow { Label = "typed" };

            await session.Table<KmTypedRow>().Insert(row, Cancel);

            Assert.Equal(7, row.Id.Value.Version);
            var read = await session.Table<KmTypedRow>().QueryKey(row.Id, Cancel);
            Assert.Equal(row.Id, read!.Id);
            Assert.Equal("typed", read.Label);
        }

        [Fact]
        public async Task A_composite_key_mixing_a_generated_part_and_a_caller_part_round_trips()
        {
            await using var session = await database.OpenSession();
            var first = new KmCompositeRow { Code = "shared", Label = "first" };
            var second = new KmCompositeRow { Code = "shared", Label = "second" };

            await session.Table<KmCompositeRow>().Insert(first, Cancel);
            await session.Table<KmCompositeRow>().Insert(second, Cancel);

            Assert.NotEqual(first.Batch, second.Batch);
            Assert.Equal(2, (await session.Table<KmCompositeRow>().Query(new { Code = "shared" }, Cancel)).Count);
            var read = Assert.Single(await session.Table<KmCompositeRow>().Query(new { second.Batch, Code = "shared" }, Cancel));
            Assert.Equal("second", read.Label);
        }

        [Fact]
        public async Task A_long_server_key_is_read_back_after_insert()
        {
            await using var session = await database.OpenSession();
            var first = new KmServerLongRow { Label = "first" };
            var second = new KmServerLongRow { Label = "second" };

            await session.Table<KmServerLongRow>().Insert(first, Cancel);
            await session.Table<KmServerLongRow>().Insert(second, Cancel);

            Assert.True(first.Id > 0);
            Assert.NotEqual(first.Id, second.Id);
            Assert.Equal("second", (await session.Table<KmServerLongRow>().QueryKey(second.Id, Cancel))!.Label);
        }

        [Fact]
        public async Task An_int_key_supplied_by_the_caller_is_created_without_identity_and_inserted_as_set()
        {
            await using var session = await database.OpenSession();

            //An identity column refuses a value (SQL Server) or replaces a zero with one of its own
            //(MySQL): both values are kept only by a plain column.
            await session.Table<KmCallerIntRow>().Insert(new KmCallerIntRow { Id = 42, Label = "forty-two" }, Cancel);
            await session.Table<KmCallerIntRow>().Insert(new KmCallerIntRow { Id = 0, Label = "zero" }, Cancel);

            Assert.Equal("forty-two", (await session.Table<KmCallerIntRow>().QueryKey(42, Cancel))!.Label);
            Assert.Equal("zero", (await session.Table<KmCallerIntRow>().QueryKey(0, Cancel))!.Label);
            Assert.Equal(2, (await session.Table<KmCallerIntRow>().Query((object?)null, Cancel)).Count);
        }

        [Fact]
        public async Task An_int_key_declared_supplied_by_the_caller_is_inserted_as_set()
        {
            await using var session = await database.OpenSession();

            //The 7.0 declaration of what SelfGeneratedKey says above: a plain column, zero included.
            await session.Table<KmCallerSourceIntRow>().Insert(new KmCallerSourceIntRow { Id = 7, Label = "seven" }, Cancel);
            await session.Table<KmCallerSourceIntRow>().Insert(new KmCallerSourceIntRow { Id = 0, Label = "zero" }, Cancel);

            Assert.Equal("seven", (await session.Table<KmCallerSourceIntRow>().QueryKey(7, Cancel))!.Label);
            Assert.Equal("zero", (await session.Table<KmCallerSourceIntRow>().QueryKey(0, Cancel))!.Label);
        }

        [Fact]
        [Exercises("DatabaseTable`1.NewKey<TKey>(CancellationToken)")]
        public async Task NewKey_of_TKey_returns_a_value_from_the_key_generator()
        {
            await using var session = await database.OpenSession();

            var guid = await session.Table<KmGuidRow>().NewKey<Guid>(Cancel);
            var number = await database.Table<KmLongRow>().NewKey<long>(Cancel);
            var typed = await database.Table<KmTypedRow>().NewKey<CustomerId>(Cancel);

            Assert.Equal(7, guid.Version);
            Assert.Equal(FirstLong + 1, number);
            Assert.Equal(7, typed.Value.Version);

            //Nothing is reserved: the key is the caller's to use, here on a row it inserts itself.
            await session.Table<KmCallerIntRow>().Insert(new KmCallerIntRow { Id = (int)number, Label = "from NewKey" }, Cancel);
            Assert.Equal("from NewKey", (await session.Table<KmCallerIntRow>().QueryKey((int)number, Cancel))!.Label);
        }

        [Fact]
        public async Task BulkInsert_generates_one_key_per_row()
        {
            await using var session = await database.OpenSession();
            KmGuidRow[] guids = [new() { Label = "a" }, new() { Label = "b" }, new() { Label = "c" }];
            KmLongRow[] longs = [new() { Label = "a" }, new() { Label = "b" }];

            await session.Table<KmGuidRow>().BulkInsert(guids, Cancel);
            await session.Table<KmLongRow>().BulkInsert(longs, Cancel);

            Assert.Equal(3, guids.Select(r => r.Id).Distinct().Count());
            Assert.All(guids, r => Assert.Equal(7, r.Id.Version));
            Assert.Equal(guids.Select(r => r.Id).Order(), (await session.Table<KmGuidRow>().Query((object?)null, Cancel)).Select(r => r.Id).Order());
            Assert.Equal([FirstLong + 1, FirstLong + 2], longs.Select(r => r.Id));
            Assert.Equal([FirstLong + 1, FirstLong + 2], (await session.Table<KmLongRow>().Query((object?)null, Cancel)).Select(r => r.Id).Order());
        }
    }

    /// <summary>
    ///     Increasing values from a start the container gives it: it has no parameterless constructor,
    ///     so only code can name it, with <c>Generated&lt;TGenerator&gt;()</c>.
    /// </summary>
    public sealed class IncreasingLongKeyGenerator(long start) : KeyGenerator<long>
    {
        private long last = start;

        public override long NewKey(ColumnDescriptor column) => Interlocked.Increment(ref last);
    }

    [Table("KmGuid")]
    public sealed class KmGuidRow
    {
        [Column(KeyGenerator = typeof(GuidV7KeyGenerator))]
        public Guid Id { get; set; }

        [Column(Length = 50)]
        public string Label { get; set; } = string.Empty;
    }

    [Table("KmLong")]
    public sealed class KmLongRow
    {
        //Its generator is named in code, on the database: see KeyModelTestsBase.InitializeAsync.
        public long Id { get; set; }

        [Column(Length = 50)]
        public string Label { get; set; } = string.Empty;
    }

    [Table("KmTyped")]
    public sealed class KmTypedRow
    {
        //The generator makes a Guid, which the handler turns into the CustomerId it stores.
        [Column(KeyGenerator = typeof(GuidV7KeyGenerator))]
        public CustomerId Id { get; set; }

        [Column(Length = 50)]
        public string Label { get; set; } = string.Empty;
    }

    [Table("KmComposite")]
    public sealed class KmCompositeRow
    {
        [Column(KeyGenerator = typeof(GuidV7KeyGenerator))]
        public Guid Batch { get; set; }

        [Column(KeySource = KeySource.Caller, Length = 20)]
        public string Code { get; set; } = string.Empty;

        [Column(Length = 50)]
        public string Label { get; set; } = string.Empty;
    }

    [Table("KmServerLong")]
    public sealed class KmServerLongRow
    {
        [Column(KeySource = KeySource.Server)]
        public long Id { get; set; }

        [Column(Length = 50)]
        public string Label { get; set; } = string.Empty;
    }

    [Table("KmCallerInt")]
    public sealed class KmCallerIntRow
    {
        //A 6.7 declaration: until 7.0 the table got an identity column, which refused the value set.
        [Column(Key = KeyType.SelfGeneratedKey)]
        public int Id { get; set; }

        [Column(Length = 50)]
        public string Label { get; set; } = string.Empty;
    }

    [Table("KmCallerSourceInt")]
    public sealed class KmCallerSourceIntRow
    {
        [Column(KeySource = KeySource.Caller)]
        public int Id { get; set; }

        [Column(Length = 50)]
        public string Label { get; set; } = string.Empty;
    }
}
