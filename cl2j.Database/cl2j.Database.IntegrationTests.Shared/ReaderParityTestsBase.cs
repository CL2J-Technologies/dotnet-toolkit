using System.Data.Common;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Descriptors;
using cl2j.Database.Helpers;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     The reader the source generator wrote and the one cl2j.Database builds at run time, on the
    ///     provider's real driver: the same result set read through both must give the same entities.
    ///     The entity carries every column the drivers hand back in a shape of their own (a short for a
    ///     byte on PostgreSQL, a double for a float on MySQL, a DateTime for a DateTimeOffset on both),
    ///     each as optional, required and nullable, so a divergence between the two readers shows up on
    ///     the provider where it happens. The rest of the shared suite reads through the generated reader;
    ///     the provider-only entities of each provider project, through the run-time one.
    /// </summary>
    public abstract class ReaderParityTestsBase(IDatabaseFixture fixture) : IAsyncLifetime
    {
        public async ValueTask InitializeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<ReaderParityRow>().DropTableIfExists(CancellationToken.None);
            await session.Table<ReaderParityRow>().CreateTable();
        }

        public async ValueTask DisposeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<ReaderParityRow>().DropTableIfExists(CancellationToken.None);
            GC.SuppressFinalize(this);
        }

        [Fact]
        public async Task Both_readers_give_the_same_entities_from_the_driver()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var moment = new DateTimeOffset(2026, 9, 6, 14, 30, 15, TimeSpan.Zero);
            await session.Table<ReaderParityRow>().Insert(new ReaderParityRow
            {
                Label = "full",
                Small = 200, SmallStrict = 201, SmallMaybe = 202,
                Rate = 1.5f, RateStrict = 2.25f, RateMaybe = -0.5f,
                Moment = moment, MomentStrict = moment.AddDays(1), MomentMaybe = moment.AddDays(2),
                Day = new DateOnly(2026, 9, 6), Time = new TimeOnly(14, 30, 15), Grade = 'B',
                Level = ParityLevel.High, LevelStrict = ParityLevel.Low, LevelMaybe = ParityLevel.High,
                Amount = 12.34m, Reference = Guid.NewGuid(), Flag = true, Big = 5_000_000_000L,
                Values = [1, 2, 3],
            });
            await session.Table<ReaderParityRow>().Insert(new ReaderParityRow
            {
                Small = 1, SmallStrict = 2,
                Rate = 0.25f, RateStrict = 0.5f,
                Moment = moment, MomentStrict = moment,
                Level = ParityLevel.Low, LevelStrict = ParityLevel.High,
            });

            var descriptor = TableDescriptorFactory.Create(typeof(ReaderParityRow), fixture.CommandBuilder.DatabaseFormatter);
            var generatedReader = DbReaderExtensions.GetRowReader<ReaderParityRow>(descriptor);
            Assert.True(generatedReader.IsGenerated);

            var generated = await ReadAll(connection, generatedReader);
            var runtime = await ReadAll(connection, RuntimeRowReader.Create<ReaderParityRow>(descriptor));
            var facade = await session.Table<ReaderParityRow>().Query();

            Assert.Equal(2, generated.Count);
            Assert.Equal(2, runtime.Count);
            for (var i = 0; i < generated.Count; ++i)
            {
                AssertSame(generated[i], runtime[i], $"row {i}, run-time reader");
                AssertSame(generated[i], facade.Single(r => r.Id == generated[i].Id), $"row {i}, Query<T>");
            }

            Assert.Equal((byte)200, generated[0].Small);
            Assert.Equal(1.5f, generated[0].Rate);
            Assert.Equal(moment, generated[0].Moment);
            Assert.Equal('B', generated[0].Grade);
            Assert.Equal([1, 2, 3], generated[0].Values!);
            Assert.Null(generated[1].SmallMaybe);
            Assert.Null(generated[1].MomentMaybe);
            Assert.Null(generated[1].LevelMaybe);
            Assert.Null(generated[1].Values);
        }

        private async Task<List<ReaderParityRow>> ReadAll(DbConnection connection, DbRowReader<ReaderParityRow> reader)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = TestSql.Quote(fixture, "SELECT * FROM [ReaderParity] ORDER BY [Id]");
            await using var data = await command.ExecuteReaderAsync();
            var ordinals = reader.GetOrdinals(data);
            var rows = new List<ReaderParityRow>();
            while (await data.ReadAsync())
                rows.Add(reader.Read(data, ordinals));
            return rows;
        }

        private static void AssertSame(ReaderParityRow expected, ReaderParityRow actual, string what)
        {
            foreach (var property in typeof(ReaderParityRow).GetProperties())
            {
                var e = property.GetValue(expected);
                var a = property.GetValue(actual);
                var same = (e, a) switch
                {
                    (DateTimeOffset x, DateTimeOffset y) => x.Equals(y) && x.Offset == y.Offset,
                    (List<int> x, List<int> y) => x.SequenceEqual(y),
                    _ => Equals(e, a)
                };
                Assert.True(same, $"{what}: {property.Name} is '{e}' generated and '{a}' otherwise");
            }
        }
    }

    public enum ParityLevel
    {
        Low = 1,
        High = 2
    }

    /// <summary>The columns whose driver shape differs from the property type, each optional, required and nullable.</summary>
    [Table("ReaderParity")]
    public sealed class ReaderParityRow
    {
        [Column(Key = KeyType.Key)]
        public int Id { get; set; }

        [Column(Length = 40)]
        public string? Label { get; set; }

        public byte Small { get; set; }

        [Column(Required = true)]
        public byte SmallStrict { get; set; }

        public byte? SmallMaybe { get; set; }

        public float Rate { get; set; }

        [Column(Required = true)]
        public float RateStrict { get; set; }

        public float? RateMaybe { get; set; }

        public DateTimeOffset Moment { get; set; }

        [Column(Required = true)]
        public DateTimeOffset MomentStrict { get; set; }

        public DateTimeOffset? MomentMaybe { get; set; }

        public DateOnly? Day { get; set; }

        public TimeOnly? Time { get; set; }

        public char? Grade { get; set; }

        public ParityLevel Level { get; set; }

        [Column(Required = true)]
        public ParityLevel LevelStrict { get; set; }

        public ParityLevel? LevelMaybe { get; set; }

        [Column(Length = 18, Decimals = 2)]
        public decimal? Amount { get; set; }

        public Guid? Reference { get; set; }

        public bool? Flag { get; set; }

        public long? Big { get; set; }

        [Column(Json = true)]
        public List<int>? Values { get; set; }
    }
}
