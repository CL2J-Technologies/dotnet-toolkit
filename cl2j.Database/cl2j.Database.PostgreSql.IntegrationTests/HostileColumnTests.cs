using System.Data.Common;
using cl2j.Database.DataAnnotations;
using cl2j.Database.IntegrationTests;
using Xunit;

namespace cl2j.Database.PostgreSql.IntegrationTests
{
    /// <summary>The shared <see cref="HostileColumnTestsBase"/> on this server.</summary>
    [Collection(PostgreSqlGroup.Name)]
    public class HostileColumnTests(PostgreSqlFixture fixture) : HostileColumnTestsBase(fixture)
    {
    }

    [Table("HostileTwins")]
    public class Twin
    {
        [Column(Name = "id", Key = KeyType.Key)]
        public int Id { get; set; }

        [Column(Name = "ab", Length = 20)]
        public string Lower { get; set; } = string.Empty;

        [Column(Name = "AB", Length = 20)]
        public string Upper { get; set; } = string.Empty;
    }

    public class TwinFilter
    {
        [Column(Name = "ab", Length = 20)]
        public string Lower { get; set; } = string.Empty;

        [Column(Name = "AB", Length = 20)]
        public string Upper { get; set; } = string.Empty;
    }

    /// <summary>
    ///     Two columns that differ by case alone, which only PostgreSQL lets a table have. Npgsql
    ///     compares parameter names without case, so each needs a parameter of its own. See issue #170.
    /// </summary>
    [Collection(PostgreSqlGroup.Name)]
    public class CaseTwinColumnTests(PostgreSqlFixture fixture) : IAsyncLifetime
    {
        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        public async ValueTask InitializeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<Twin>().DropTableIfExists();
            await session.Table<Twin>().CreateTable();
        }

        public async ValueTask DisposeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<Twin>().DropTableIfExists();
            GC.SuppressFinalize(this);
        }

        private async Task Holds(DbConnection connection, string lower, string upper)
        {
            var row = Assert.Single(await fixture.Database.Use(connection).Table<Twin>().Query());
            Assert.Equal((lower, upper), (row.Lower, row.Upper));
        }

        [Fact]
        public async Task Each_column_is_given_its_own_value()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            await session.Table<Twin>().Insert(new Twin { Lower = "lower", Upper = "upper" }, Cancel);
            await Holds(connection, "lower", "upper");

            var twin = Assert.Single(await session.Table<Twin>().Query(Cancel));
            twin.Lower = "l";
            twin.Upper = "U";
            await session.Table<Twin>().Update(twin, Cancel);
            await Holds(connection, "l", "U");

            twin.Upper = "changed";
            await session.Table<Twin>().UpdateColumn(twin, "AB", twin.Upper, Cancel);
            await Holds(connection, "l", "changed");

            var found = await session.Table<Twin>().QuerySingle((object)new TwinFilter { Lower = "l", Upper = "changed" }, Cancel);
            Assert.NotNull(found);

            await session.Table<Twin>().BulkInsert([new Twin { Lower = "b", Upper = "B" }], Cancel);
            Assert.Single(await session.Table<Twin>().Query((object)new TwinFilter { Lower = "b", Upper = "B" }, Cancel));
        }
    }
}
