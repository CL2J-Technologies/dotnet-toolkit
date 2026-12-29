using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using cl2j.Database.Exceptions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using cl2j.Database.Keys;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     What each kind of key means at run time, and that <c>NewKey</c>, <c>Insert</c>
    ///     and <c>BulkInsert</c> agree on it (issue #69).
    ///
    ///     <para>
    ///     A key with a generator: the library generates the value on insert and
    ///     replaces one already set. A key the caller supplies (<c>KeySource.Caller</c>, with a generator for
    ///     NewKey): insert sends it as set. A plain key (<c>IsKey</c>): an int or long is a server identity
    ///     that insert writes back onto the entity, a Guid is a server default, anything else is
    ///     supplied by the caller. <c>NewKey</c> serves the two generated string kinds.
    ///     </para>
    /// </summary>
    public abstract class KeySemanticsTestsBase(IDatabaseFixture fixture) : IAsyncLifetime
    {
        private static readonly TestTable[] Tables =
        [
            TestTable.Of<KsGeneratedRow>(), TestTable.Of<KsCallerRow>(), TestTable.Of<KsIntRow>(), TestTable.Of<KsLongRow>(), TestTable.Of<KsGuidRow>(), TestTable.Of<KsStringRow>()
        ];

        public async ValueTask InitializeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            foreach (var table in Tables)
                await table.DropIfExists(session, CancellationToken.None);

            await session.Table<KsGeneratedRow>().CreateTable();
            await session.Table<KsCallerRow>().CreateTable();
            await session.Table<KsIntRow>().CreateTable();
            await session.Table<KsLongRow>().CreateTable();
            await session.Table<KsGuidRow>().CreateTable();
            await session.Table<KsStringRow>().CreateTable();
        }

        public async ValueTask DisposeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            foreach (var table in Tables)
                await table.DropIfExists(session, CancellationToken.None);
            GC.SuppressFinalize(this);
        }

        #region A generated key

        [Fact]
        public async Task NewKey_gives_a_prefixed_key_for_a_generated_key_entity()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            var key = await session.Table<KsGeneratedRow>().NewKey();

            Assert.StartsWith("ksg_", key, StringComparison.Ordinal);
        }

        [Fact]
        public async Task NewKey_through_IDatabase_gives_a_key_for_a_generated_key_entity()
        {
            var database = fixture.CreateDatabase(new DatabaseOptions(), NullLogger.Instance);

            var key = await database.Table<KsGeneratedRow>().NewKey();

            Assert.StartsWith("ksg_", key, StringComparison.Ordinal);
        }

        [Fact]
        public async Task Insert_fills_in_a_generated_key()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var row = new KsGeneratedRow { Label = "x" };

            await session.Table<KsGeneratedRow>().Insert(row);

            Assert.StartsWith("ksg_", row.Id, StringComparison.Ordinal);
            Assert.Equal("x", (await session.Table<KsGeneratedRow>().QueryKey(row.Id))!.Label);
        }

        [Fact]
        public async Task Insert_replaces_a_generated_key_set_beforehand()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var row = new KsGeneratedRow { Id = "mine", Label = "x" };

            await session.Table<KsGeneratedRow>().Insert(row);

            Assert.NotEqual("mine", row.Id);
            Assert.StartsWith("ksg_", row.Id, StringComparison.Ordinal);
            Assert.Null(await session.Table<KsGeneratedRow>().QueryKey("mine"));
            Assert.NotNull(await session.Table<KsGeneratedRow>().QueryKey(row.Id));
        }

        [Fact]
        public async Task BulkInsert_fills_in_every_generated_key()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var rows = Enumerable.Range(0, 5).Select(i => new KsGeneratedRow { Label = $"row{i}" }).ToList();

            await session.Table<KsGeneratedRow>().BulkInsert(rows);

            Assert.All(rows, r => Assert.StartsWith("ksg_", r.Id, StringComparison.Ordinal));
            Assert.Equal(5, rows.Select(r => r.Id).Distinct().Count());
            foreach (var row in rows)
                Assert.Equal(row.Label, (await session.Table<KsGeneratedRow>().QueryKey(row.Id))!.Label);
        }

        #endregion

        #region A key the caller supplies

        [Fact]
        [Exercises("IDatabaseTable`1.NewKey(CancellationToken)")]
        public async Task NewKey_gives_a_prefixed_key_for_a_caller_key_entity_and_two_calls_differ()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            var first = await session.Table<KsCallerRow>().NewKey();
            var second = await session.Table<KsCallerRow>().NewKey();

            Assert.StartsWith("ksc_", first, StringComparison.Ordinal);
            Assert.StartsWith("ksc_", second, StringComparison.Ordinal);
            Assert.NotEqual(first, second);
        }

        [Fact]
        public async Task Insert_sends_a_key_the_caller_supplies_as_set()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var key = await session.Table<KsCallerRow>().NewKey();
            var row = new KsCallerRow { Id = key, Label = "x" };

            await session.Table<KsCallerRow>().Insert(row);

            Assert.Equal(key, row.Id);
            Assert.Equal("x", (await session.Table<KsCallerRow>().QueryKey(key))!.Label);
        }

        [Fact]
        public async Task BulkInsert_sends_keys_the_caller_supplies_as_set()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var rows = new List<KsCallerRow>();
            for (var i = 0; i < 5; i++)
                rows.Add(new KsCallerRow { Id = await session.Table<KsCallerRow>().NewKey(), Label = $"row{i}" });
            var keys = rows.Select(r => r.Id).ToList();

            await session.Table<KsCallerRow>().BulkInsert(rows);

            Assert.Equal(keys, rows.Select(r => r.Id).ToList());
            foreach (var row in rows)
                Assert.Equal(row.Label, (await session.Table<KsCallerRow>().QueryKey(row.Id))!.Label);
        }

        #endregion

        #region Key: identity

        [Fact]
        public async Task Insert_writes_the_int_identity_back_onto_the_entity()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var row = new KsIntRow { Label = "first" };

            await session.Table<KsIntRow>().Insert(row);
            var other = await session.Table<KsIntRow>().Insert<int>(new KsIntRow { Label = "second" });

            Assert.True(row.Id > 0);
            Assert.NotEqual(row.Id, other);
            Assert.Equal("first", (await session.Table<KsIntRow>().QueryKey(row.Id))!.Label);
            Assert.Equal("second", (await session.Table<KsIntRow>().QueryKey(other))!.Label);
        }

        [Fact]
        public async Task Insert_writes_the_long_identity_back_onto_the_entity()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var row = new KsLongRow { Label = "first" };

            await session.Table<KsLongRow>().Insert(row);
            var other = await session.Table<KsLongRow>().Insert<long>(new KsLongRow { Label = "second" });

            Assert.True(row.Id > 0);
            Assert.NotEqual(row.Id, other);
            Assert.Equal("first", (await session.Table<KsLongRow>().QueryKey(row.Id))!.Label);
            Assert.Equal("second", (await session.Table<KsLongRow>().QueryKey(other))!.Label);
        }

        [Fact]
        public async Task Insert_through_IDatabase_writes_the_identity_on_the_entity()
        {
            var database = fixture.CreateDatabase(new DatabaseOptions(), NullLogger.Instance);

            var first = new KsIntRow { Label = "a" };
            var second = new KsIntRow { Label = "b" };
            await database.Table<KsIntRow>().Insert(first);
            await database.Table<KsIntRow>().Insert(second);

            Assert.True(first.Id > 0);
            Assert.True(second.Id > 0);
            Assert.NotEqual(first.Id, second.Id);
        }

        [Fact]
        public async Task NewKey_throws_for_an_identity_key_entity()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            await Assert.ThrowsAsync<DatabaseException>(() => session.Table<KsIntRow>().NewKey());
            await Assert.ThrowsAsync<DatabaseException>(() => session.Table<KsLongRow>().NewKey());
        }

        #endregion

        #region Key: Guid and string

        [Fact]
        public async Task Insert_leaves_a_Guid_key_to_the_server()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            await session.Table<KsGuidRow>().Insert(new KsGuidRow { Label = "guid" });

            var read = Assert.Single(await session.Table<KsGuidRow>().Query(new { Label = "guid" }));
            Assert.NotEqual(Guid.Empty, read.Id);
        }

        [Fact]
        public async Task NewKey_throws_for_a_Guid_key_entity()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            await Assert.ThrowsAsync<DatabaseException>(() => session.Table<KsGuidRow>().NewKey());
        }

        [Fact]
        public async Task Insert_sends_a_string_key_as_set()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            await session.Table<KsStringRow>().Insert(new KsStringRow { Code = "chosen", Label = "x" });

            Assert.Equal("x", (await session.Table<KsStringRow>().QueryKey("chosen"))!.Label);
        }

        [Fact]
        public async Task NewKey_throws_for_a_string_key_entity()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            await Assert.ThrowsAsync<DatabaseException>(() => session.Table<KsStringRow>().NewKey());
        }

        #endregion
    }

    [Table("KsGenerated")]
    public sealed class KsGeneratedRow
    {
        [Column(Name = "Id", IsKey = true, Length = 40, KeyGenerator = typeof(KsGeneratedKeys))]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "Label", Length = 50)]
        public string Label { get; set; } = string.Empty;
    }

    [Table("KsCaller")]
    public sealed class KsCallerRow
    {
        [Column(Name = "Id", IsKey = true, KeySource = KeySource.Caller, Length = 40, KeyGenerator = typeof(KsCallerKeys))]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "Label", Length = 50)]
        public string Label { get; set; } = string.Empty;
    }

    [Table("KsInt")]
    public sealed class KsIntRow
    {
        [Column(Name = "Id", IsKey = true)]
        public int Id { get; set; }

        [Column(Name = "Label", Length = 50)]
        public string Label { get; set; } = string.Empty;
    }

    [Table("KsLong")]
    public sealed class KsLongRow
    {
        [Column(Name = "Id", IsKey = true)]
        public long Id { get; set; }

        [Column(Name = "Label", Length = 50)]
        public string Label { get; set; } = string.Empty;
    }

    [Table("KsGuid")]
    public sealed class KsGuidRow
    {
        [Column(Name = "Id", IsKey = true)]
        public Guid Id { get; set; }

        [Column(Name = "Label", Length = 50)]
        public string Label { get; set; } = string.Empty;
    }

    [Table("KsString")]
    public sealed class KsStringRow
    {
        [Column(Name = "Code", IsKey = true, Length = 50)]
        public string Code { get; set; } = string.Empty;

        [Column(Name = "Label", Length = 50)]
        public string Label { get; set; } = string.Empty;
    }
}
