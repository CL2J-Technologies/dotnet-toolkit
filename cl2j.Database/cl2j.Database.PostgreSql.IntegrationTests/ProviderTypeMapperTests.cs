using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;
using cl2j.Database.IntegrationTests;
using cl2j.Database.TypeHandlers;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cl2j.Database.PostgreSql.IntegrationTests
{
    /// <summary>
    ///     Column types only PostgreSQL knows, or knows under another name than the stored type
    ///     says, named by a mapper. Binary COPY refuses a value written as anything else than the
    ///     type of its column.
    /// </summary>
    [Collection(PostgreSqlGroup.Name)]
    public class ProviderTypeMapperTests(PostgreSqlFixture fixture) : IAsyncLifetime
    {
        private ServiceProvider provider = null!;
        private IDatabase database = null!;

        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        public async ValueTask InitializeAsync()
        {
            var services = new ServiceCollection();
            services.AddPostgreSqlDatabase(o => o.ConnectionString = fixture.ConnectionString)
                .UseTypeMapper(ours => new Journal(ours));
            provider = services.BuildServiceProvider();
            database = provider.GetRequiredService<IDatabase>();

            await using var session = await database.OpenSession();
            await session.Table<Entry>().DropTableIfExists(Cancel);
            await session.Table<Entry>().CreateTable();
        }

        public async ValueTask DisposeAsync()
        {
            await using (var session = await database.OpenSession())
                await session.Table<Entry>().DropTableIfExists(CancellationToken.None);
            await provider.DisposeAsync();
            GC.SuppressFinalize(this);
        }

        [Fact]
        public async Task Bulk_insert_writes_each_column_in_the_type_the_mapper_named()
        {
            await using var session = await database.OpenSession(Cancel);

            await session.Table<Entry>().BulkInsert([Sample(1), Sample(2)], Cancel);

            var rows = (await session.Table<Entry>().Query(Cancel)).OrderBy(e => e.Id).ToList();
            Assert.Equal([1, 2], rows.Select(e => e.Id));
            Assert.All(rows, row => AssertSample(row));
        }

        [Fact]
        public async Task An_insert_and_a_query_follow_the_named_types()
        {
            await using var session = await database.OpenSession(Cancel);
            var entry = Sample(1);
            //A jsonb column takes no text parameter, with a mapper or with a TypeName.
            await session.Table<Entry>().BulkInsert([entry], Cancel);

            var expected = Sample(1);
            Assert.Single(await session.Table<Entry>().Query(new { Day = expected.Day.Date }, Cancel));
            Assert.Single(await session.Table<Entry>().Query(new { expected.Nick, expected.Visits, expected.Active }, Cancel));
            AssertSample((await session.Table<Entry>().QueryKey(1, Cancel))!);
        }

        private static Entry Sample(int id) => new()
        {
            Id = id,
            Day = new DateTime(2026, 3, 4, 13, 30, 0),
            Visits = 42,
            Rank = Level.High,
            Code = "abcde",
            Letter = true,
            Nick = "neo",
            Seen = new DateTime(2026, 1, 2, 3, 4, 5),
            Settings = "{\"a\": 1}",
            Score = 12.5m,
            Active = true,
        };

        private static void AssertSample(Entry row)
            => Assert.Equal(
                [new DateTime(2026, 3, 4), 42, Level.High, "abcde", true, "neo", new DateTime(2026, 1, 2, 3, 4, 5), "{\"a\": 1}", 12.5m, true],
                new object?[] { row.Day, row.Visits, row.Rank, row.Code, row.Letter, row.Nick, row.Seen, row.Settings, row.Score, row.Active });

        private enum Level
        {
            Low,
            High
        }

        [Table("Entries")]
        private sealed class Entry
        {
            [Column(Key = KeyType.Key)]
            public int Id { get; set; }

            //Required, so read with the typed getters, which convert from date and bigint.
            [Column(Required = true)]
            public DateTime Day { get; set; }

            [Column(Required = true)]
            public int Visits { get; set; }

            public Level Rank { get; set; }

            public string Code { get; set; } = string.Empty;

            public bool Letter { get; set; }

            public string Nick { get; set; } = string.Empty;

            public DateTime Seen { get; set; }

            public string Settings { get; set; } = string.Empty;

            public decimal Score { get; set; }

            public bool Active { get; set; }
        }

        private sealed class YesNo : TypeHandler<bool, string>
        {
            public override string ToStored(bool value) => value ? "Y" : "N";

            public override bool FromStored(string value) => value == "Y";
        }

        private sealed class Journal(TypeMapper inner) : DelegatingTypeMapper(inner)
        {
            private readonly YesNo yesNo = new();

            //One letter in a char(1) column.
            public override TypeHandler? GetHandler(ColumnDescriptor column)
                => column.Name == nameof(Entry.Letter) ? yesNo : base.GetHandler(column);

            public override string? GetColumnType(ColumnDescriptor column) => column.Name switch
            {
                nameof(Entry.Day) => "date",
                nameof(Entry.Visits) => "bigint",
                nameof(Entry.Rank) => "smallint",
                nameof(Entry.Code) => "char(5)",
                nameof(Entry.Letter) => "char(1)",
                nameof(Entry.Nick) => "character varying(20)",
                nameof(Entry.Seen) => "timestamp(3) without time zone",
                nameof(Entry.Settings) => "jsonb",
                nameof(Entry.Score) => "numeric(10, 2)",
                _ => base.GetColumnType(column),
            };
        }
    }
}
