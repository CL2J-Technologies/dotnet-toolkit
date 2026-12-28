using System.Text.RegularExpressions;
using cl2j.Database.Configuration;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using cl2j.Database.Keys;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     A prefixed string key against a real server, declared on the attribute and in code, with both
    ///     orderings: the key is written to the entity, stored and read back as made, and its digits are in
    ///     time order or random as declared.
    /// </summary>
    public abstract partial class PrefixedKeyTestsBase(IDatabaseFixture fixture) : IAsyncLifetime
    {
        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        [GeneratedRegex("^[0-9a-f]{32}$")]
        private static partial Regex Digits();

        public async ValueTask InitializeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<PrefixedTimeRow>().DropTableIfExists(Cancel);
            await session.Table<PrefixedTimeRow>().CreateTable(Cancel);
            await session.Table<PrefixedRandomRow>().DropTableIfExists(Cancel);
            await session.Table<PrefixedRandomRow>().CreateTable(Cancel);
            await session.Table<PrefixedCodeRow>().DropTableIfExists(Cancel);
            await session.Table<PrefixedCodeRow>().CreateTable(Cancel);
        }

        public async ValueTask DisposeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<PrefixedTimeRow>().DropTableIfExists(CancellationToken.None);
            await session.Table<PrefixedRandomRow>().DropTableIfExists(CancellationToken.None);
            await session.Table<PrefixedCodeRow>().DropTableIfExists(CancellationToken.None);
            GC.SuppressFinalize(this);
        }

        private static async Task<List<string>> Insert<T>(IDatabase database, Func<T> create, Func<T, string> key, int count) where T : class
        {
            var keys = new List<string>();
            for (var i = 0; i < count; i++)
            {
                var row = create();
                await database.Table<T>().Insert(row, Cancel);
                keys.Add(key(row));
                //A version 7 key is ordered to the millisecond.
                await Task.Delay(3, Cancel);
            }

            return keys;
        }

        private static void AssertShape(IEnumerable<string> keys, string prefix, int version)
            => Assert.All(keys, key =>
            {
                Assert.StartsWith(prefix, key, StringComparison.Ordinal);
                Assert.Matches(Digits(), key[prefix.Length..]);
                Assert.Equal(version, Guid.ParseExact(key[prefix.Length..], "N").Version);
            });

        [Fact]
        public async Task A_key_prefixed_on_the_attribute_is_time_ordered_by_default()
        {
            var keys = await Insert(fixture.Database, () => new PrefixedTimeRow { Label = "a" }, r => r.Id, 8);

            AssertShape(keys, "ti_", 7);
            Assert.Equal(keys.OrderBy(k => k, StringComparer.Ordinal), keys);
            Assert.Equal(keys.Count, keys.Distinct(StringComparer.Ordinal).Count());
            Assert.Equal("a", (await fixture.Database.Table<PrefixedTimeRow>().QueryKey(keys[3], Cancel))!.Label);
        }

        [Fact]
        public async Task A_key_prefixed_on_the_attribute_with_a_random_ordering_is_a_random_Guid()
        {
            var keys = await Insert(fixture.Database, () => new PrefixedRandomRow { Label = "b" }, r => r.Id, 24);

            AssertShape(keys, "ra_", 4);
            Assert.Equal(keys.Count, keys.Distinct(StringComparer.Ordinal).Count());
            //24 random keys are in the order they were made with a chance of 1 in 24!.
            Assert.NotEqual(keys.OrderBy(k => k, StringComparer.Ordinal), keys);
            Assert.Equal("b", (await fixture.Database.Table<PrefixedRandomRow>().QueryKey(keys[5], Cancel))!.Label);
        }

        [Fact]
        public async Task A_bulk_insert_makes_the_prefixed_keys_too()
        {
            var rows = Enumerable.Range(0, 6).Select(i => new PrefixedTimeRow { Label = $"bulk {i}" }).ToList();

            await fixture.Database.Table<PrefixedTimeRow>().BulkInsert(rows, cancellationToken: Cancel);

            AssertShape(rows.Select(r => r.Id), "ti_", 7);
            Assert.Equal(rows.Count, (await fixture.Database.Table<PrefixedTimeRow>().Query(Cancel)).Count);
        }

        [Theory]
        [InlineData(KeyOrdering.TimeOrdered, 7)]
        [InlineData(KeyOrdering.Random, 4)]
        public async Task A_key_prefixed_in_code_follows_the_ordering_it_was_given(KeyOrdering ordering, int version)
        {
            using var host = new HostBuilder().ConfigureServices(services =>
                fixture.AddDatabase(services, null, o => o.ConnectionString = fixture.ConnectionString)
                    .Entity<PrefixedCodeRow>(e => e.Key(r => r.Id).Prefixed("co_", ordering))).Build();
            await host.StartAsync(Cancel);
            var database = host.Services.GetRequiredService<IDatabase>();

            var keys = await Insert(database, () => new PrefixedCodeRow { Label = "c" }, r => r.Id, 6);

            AssertShape(keys, "co_", version);
            Assert.Equal("c", (await database.Table<PrefixedCodeRow>().QueryKey(keys[2], Cancel))!.Label);
            if (ordering == KeyOrdering.TimeOrdered)
                Assert.Equal(keys.OrderBy(k => k, StringComparer.Ordinal), keys);
        }

        [Table("PrefixedTime")]
        public sealed class PrefixedTimeRow
        {
            [Column(Name = "Id", KeyPrefix = "ti_", Length = 36)]
            public string Id { get; set; } = string.Empty;

            [Column(Name = "Label", Length = 50)]
            public string Label { get; set; } = string.Empty;
        }

        [Table("PrefixedRandom")]
        public sealed class PrefixedRandomRow
        {
            [Column(Name = "Id", KeyPrefix = "ra_", KeyOrdering = KeyOrdering.Random, Length = 36)]
            public string Id { get; set; } = string.Empty;

            [Column(Name = "Label", Length = 50)]
            public string Label { get; set; } = string.Empty;
        }

        //No key attribute: the key is the Id by convention, and the prefix is given in code.
        [Table("PrefixedCode")]
        public sealed class PrefixedCodeRow
        {
            [Column(Name = "Id", Length = 36)]
            public string Id { get; set; } = string.Empty;

            [Column(Name = "Label", Length = 50)]
            public string Label { get; set; } = string.Empty;
        }
    }
}
