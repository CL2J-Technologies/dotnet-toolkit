using cl2j.Database.DataAnnotations;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     Defects found while checking the 6.6.0 documentation (issues #80 and #81), each checked
    ///     against a real server on every provider.
    /// </summary>
    public abstract class DefectFixTestsBase(IDatabaseFixture fixture) : IAsyncLifetime
    {
        private static readonly TestTable[] Tables = [TestTable.Of<GeneratedKeyBulkRow>(), TestTable.Of<JsonDefaultRow>(), TestTable.Of<JsonUnicodeRow>(), TestTable.Of<CompositeKeyRow>(), TestTable.Of<CompositeGuidKeyRow>()];

        public async ValueTask InitializeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            foreach (var table in Tables)
                await table.DropIfExists(session, CancellationToken.None);
        }

        public async ValueTask DisposeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            foreach (var table in Tables)
                await table.DropIfExists(session, CancellationToken.None);
            GC.SuppressFinalize(this);
        }

        [Fact]
        public async Task BulkInsert_of_a_lazy_sequence_keeps_the_generated_keys()
        {
            //The keys were generated on one enumeration of a lazy Select and the provider enumerated
            //again, building fresh items that had no key: the insert failed on a NULL key.
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<GeneratedKeyBulkRow>().CreateTable();

            var lazy = Enumerable.Range(1, 5).Select(i => new GeneratedKeyBulkRow { Label = $"row {i}" });
            await session.Table<GeneratedKeyBulkRow>().BulkInsert(lazy);

            var rows = await session.Table<GeneratedKeyBulkRow>().Query();
            Assert.Equal(5, rows.Count);
            Assert.All(rows, r => Assert.StartsWith("gkb_", r.Id));
            Assert.Equal(5, rows.Select(r => r.Id).Distinct().Count());
        }

        [Fact]
        public async Task Insert_keeps_a_json_property_that_holds_its_type_default()
        {
            //Count = 0 was not written (the type default), and read back as the initializer's 3.
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<JsonDefaultRow>().CreateTable();

            await session.Table<JsonDefaultRow>().Insert(new JsonDefaultRow { Code = "a", Retry = new RetryPolicy { Count = 0, Enabled = false, Label = null } });

            var retry = (await session.Table<JsonDefaultRow>().QueryKey("a"))!.Retry!;
            Assert.Equal(0, retry.Count);
            Assert.False(retry.Enabled);
            Assert.Null(retry.Label);
        }

        [Fact]
        public async Task Update_keeps_a_json_property_that_holds_its_type_default()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<JsonDefaultRow>().CreateTable();
            var row = new JsonDefaultRow { Code = "a", Retry = new RetryPolicy { Count = 7, Enabled = true, Label = "x" } };
            await session.Table<JsonDefaultRow>().Insert(row);

            row.Retry = new RetryPolicy { Count = 0, Enabled = false, Label = null };
            await session.Table<JsonDefaultRow>().Update(row);

            var retry = (await session.Table<JsonDefaultRow>().QueryKey("a"))!.Retry!;
            Assert.Equal(0, retry.Count);
            Assert.False(retry.Enabled);
            Assert.Null(retry.Label);
        }

        [Fact]
        public async Task BulkInsert_keeps_a_json_property_that_holds_its_type_default()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<JsonDefaultRow>().CreateTable();

            await session.Table<JsonDefaultRow>().BulkInsert(new[]
            {
                new JsonDefaultRow { Code = "a", Retry = new RetryPolicy { Count = 0, Enabled = false, Label = null } },
                new JsonDefaultRow { Code = "b", Retry = new RetryPolicy { Count = 5, Enabled = true } },
            });

            var a = (await session.Table<JsonDefaultRow>().QueryKey("a"))!.Retry!;
            Assert.Equal(0, a.Count);
            Assert.False(a.Enabled);
            Assert.Null(a.Label);
            Assert.Equal(5, (await session.Table<JsonDefaultRow>().QueryKey("b"))!.Retry!.Count);
        }

        private static readonly string[] NonLatin = ["Привет", "日本", "café", "😀"];

        [Fact]
        public async Task Insert_round_trips_non_latin_text_in_a_json_column()
        {
            //SQL Server created the column as varchar, so every character outside the collation came
            //back as '?'.
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<JsonUnicodeRow>().CreateTable();

            await session.Table<JsonUnicodeRow>().Insert(new JsonUnicodeRow { Code = "a", Tags = [.. NonLatin] });

            Assert.Equal(NonLatin, (await session.Table<JsonUnicodeRow>().QueryKey("a"))!.Tags);
        }

        [Fact]
        public async Task BulkInsert_round_trips_non_latin_text_in_a_json_column()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<JsonUnicodeRow>().CreateTable();

            await session.Table<JsonUnicodeRow>().BulkInsert(new[]
            {
                new JsonUnicodeRow { Code = "a", Tags = [.. NonLatin] },
                new JsonUnicodeRow { Code = "b", Tags = ["plain"] },
            });

            Assert.Equal(NonLatin, (await session.Table<JsonUnicodeRow>().QueryKey("a"))!.Tags);
            Assert.Equal(["plain"], (await session.Table<JsonUnicodeRow>().QueryKey("b"))!.Tags);
        }

        [Fact]
        public async Task A_json_column_with_a_length_round_trips_non_latin_text()
        {
            //A bounded column is nvarchar(n) on SQL Server, varchar(n) elsewhere.
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<JsonUnicodeRow>().CreateTable();

            await session.Table<JsonUnicodeRow>().Insert(new JsonUnicodeRow { Code = "a", Bounded = [.. NonLatin] });

            Assert.Equal(NonLatin, (await session.Table<JsonUnicodeRow>().QueryKey("a"))!.Bounded);
        }

        [Fact]
        public async Task A_composite_key_table_is_created_and_Insert_sends_every_key_column()
        {
            //One PRIMARY KEY per key column failed with "multiple primary keys". Both columns are
            //now one table-level constraint, and both are supplied by the caller: an int that is
            //part of a composite key is not an identity.
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<CompositeKeyRow>().CreateTable();

            await session.Table<CompositeKeyRow>().Insert(new CompositeKeyRow { TenantId = "a", Number = 1, Label = "a1" });
            await session.Table<CompositeKeyRow>().Insert(new CompositeKeyRow { TenantId = "a", Number = 2, Label = "a2" });
            await session.Table<CompositeKeyRow>().Insert(new CompositeKeyRow { TenantId = "b", Number = 1, Label = "b1" });

            var rows = await session.Table<CompositeKeyRow>().Query();
            Assert.Equal(3, rows.Count);
            Assert.Equal("b1", Assert.Single(await session.Table<CompositeKeyRow>().Query(new { TenantId = "b", Number = 1 })).Label);
        }

        [Fact]
        public async Task A_composite_key_refuses_a_duplicate()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<CompositeKeyRow>().CreateTable();
            await session.Table<CompositeKeyRow>().Insert(new CompositeKeyRow { TenantId = "a", Number = 1, Label = "first" });

            //The same pair twice: the primary key spans both columns, not each one alone.
            await Assert.ThrowsAsync(fixture.ServerExceptionType, () => session.Table<CompositeKeyRow>().Insert(new CompositeKeyRow { TenantId = "a", Number = 1, Label = "second" }));
        }

        [Fact]
        public async Task BulkInsert_sends_every_column_of_a_composite_key()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<CompositeKeyRow>().CreateTable();

            await session.Table<CompositeKeyRow>().BulkInsert(new[]
            {
                new CompositeKeyRow { TenantId = "a", Number = 1, Label = "a1" },
                new CompositeKeyRow { TenantId = "a", Number = 2, Label = "a2" },
                new CompositeKeyRow { TenantId = "b", Number = 1, Label = "b1" },
            });

            var rows = await session.Table<CompositeKeyRow>().Query();
            Assert.Equal(3, rows.Count);
            Assert.Equal(["a1", "a2", "b1"], rows.OrderBy(r => r.TenantId).ThenBy(r => r.Number).Select(r => r.Label));
        }

        [Fact]
        public async Task Update_and_Delete_find_a_composite_key_row_by_every_key_column()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<CompositeKeyRow>().CreateTable();
            await session.Table<CompositeKeyRow>().BulkInsert(new[]
            {
                new CompositeKeyRow { TenantId = "a", Number = 1, Label = "a1" },
                new CompositeKeyRow { TenantId = "a", Number = 2, Label = "a2" },
                new CompositeKeyRow { TenantId = "b", Number = 1, Label = "b1" },
            });

            await session.Table<CompositeKeyRow>().Update(new CompositeKeyRow { TenantId = "a", Number = 2, Label = "changed" });

            var rows = await session.Table<CompositeKeyRow>().Query();
            Assert.Equal("changed", rows.Single(r => r.TenantId == "a" && r.Number == 2).Label);
            Assert.Equal("a1", rows.Single(r => r.TenantId == "a" && r.Number == 1).Label);
            Assert.Equal("b1", rows.Single(r => r.TenantId == "b").Label);

            await session.Table<CompositeKeyRow>().Delete(new CompositeKeyRow { TenantId = "a", Number = 1 });

            rows = await session.Table<CompositeKeyRow>().Query();
            Assert.Equal(2, rows.Count);
            Assert.DoesNotContain(rows, r => r.TenantId == "a" && r.Number == 1);
        }

        [Fact]
        public async Task UpdateColumn_works_on_a_composite_key_row()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<CompositeKeyRow>().CreateTable();
            await session.Table<CompositeKeyRow>().BulkInsert(new[]
            {
                new CompositeKeyRow { TenantId = "a", Number = 1, Label = "a1" },
                new CompositeKeyRow { TenantId = "a", Number = 2, Label = "a2" },
            });

            await session.Table<CompositeKeyRow>().UpdateColumn(new CompositeKeyRow { TenantId = "a", Number = 2 }, "Label", "only this one");

            var rows = await session.Table<CompositeKeyRow>().Query();
            Assert.Equal("a1", rows.Single(r => r.Number == 1).Label);
            Assert.Equal("only this one", rows.Single(r => r.Number == 2).Label);
        }

        [Fact]
        public async Task QueryKey_still_requires_exactly_one_key()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<CompositeKeyRow>().CreateTable();

            await Assert.ThrowsAsync<Exceptions.DatabaseException>(() => session.Table<CompositeKeyRow>().QueryKey("a"));
            await Assert.ThrowsAsync<Exceptions.DatabaseException>(() => session.Table<CompositeKeyRow>().DeleteKey("a"));
        }

        [Fact]
        public async Task A_guid_that_is_part_of_a_composite_key_is_supplied_by_the_caller()
        {
            //A Guid key alone is filled by the server (DEFAULT NEWID()); inside a composite key it is
            //an ordinary NOT NULL column with no default, so the value sent must be the one stored.
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<CompositeGuidKeyRow>().CreateTable();
            var group = Guid.NewGuid();
            var other = Guid.NewGuid();

            await session.Table<CompositeGuidKeyRow>().Insert(new CompositeGuidKeyRow { GroupId = group, Code = "x", Label = "inserted" });
            await session.Table<CompositeGuidKeyRow>().BulkInsert(new[] { new CompositeGuidKeyRow { GroupId = other, Code = "y", Label = "bulk" } });

            var rows = await session.Table<CompositeGuidKeyRow>().Query();
            Assert.Equal("inserted", rows.Single(r => r.GroupId == group && r.Code == "x").Label);
            Assert.Equal("bulk", rows.Single(r => r.GroupId == other && r.Code == "y").Label);
        }
    }

    /// <summary>Every initializer differs from the type default, so a value that is not written reads back wrong.</summary>
    public sealed class RetryPolicy
    {
        public int Count { get; set; } = 3;
        public bool Enabled { get; set; } = true;
        public string? Label { get; set; } = "default";
    }

    [Table("Def660JsonDefault")]
    public sealed class JsonDefaultRow
    {
        [Column(Name = "Code", Key = KeyType.Key, Length = 20)]
        public string Code { get; set; } = string.Empty;

        [Column(Name = "Retry", Json = true)]
        public RetryPolicy? Retry { get; set; }
    }

    [Table("Def660GeneratedKeyBulk")]
    public sealed class GeneratedKeyBulkRow
    {
        [Column(Name = "Id", Key = KeyType.AutoGeneratedKey, Length = 40, KeyPrefix = "gkb_")]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "Label", Length = 50)]
        public string Label { get; set; } = string.Empty;
    }

    [Table("Def660JsonUnicode")]
    public sealed class JsonUnicodeRow
    {
        [Column(Name = "Code", Key = KeyType.Key, Length = 20)]
        public string Code { get; set; } = string.Empty;

        [Column(Name = "Tags", Json = true)]
        public List<string>? Tags { get; set; }

        [Column(Name = "Bounded", Json = true, Length = 200)]
        public List<string>? Bounded { get; set; }
    }

    [Table("Def660CompositeKey")]
    public sealed class CompositeKeyRow
    {
        [Column(Name = "TenantId", Key = KeyType.Key, Length = 20)]
        public string TenantId { get; set; } = string.Empty;

        [Column(Name = "Number", Key = KeyType.Key)]
        public int Number { get; set; }

        [Column(Name = "Label", Length = 50)]
        public string Label { get; set; } = string.Empty;
    }

    [Table("Def660CompositeGuidKey")]
    public sealed class CompositeGuidKeyRow
    {
        [Column(Name = "GroupId", Key = KeyType.Key)]
        public Guid GroupId { get; set; }

        [Column(Name = "Code", Key = KeyType.Key, Length = 20)]
        public string Code { get; set; } = string.Empty;

        [Column(Name = "Label", Length = 50)]
        public string Label { get; set; } = string.Empty;
    }
}
