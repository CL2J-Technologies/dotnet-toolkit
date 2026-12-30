using cl2j.Database.DataAnnotations;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>SQL Server's run of the shared <see cref="KeyCharacterTestsBase"/>.</summary>
    [Collection(SqlServerCollection.Name)]
    public class KeyCharacterTests(SqlServerFixture fixture) : KeyCharacterTestsBase(fixture)
    {
        private readonly SqlServerFixture fixture = fixture;

        [Fact]
        public async Task A_key_declared_unicode_holds_and_finds_any_character()
        {
            var cancel = TestContext.Current.CancellationToken;
            await using var connection = await fixture.OpenAsync();
            var table = connection.Table<KeyWideRow>();
            await table.DropTableIfExists(cancel);
            await table.CreateTable(cancel);
            await table.Insert(new KeyWideRow { Id = "\u0101dmin", Label = "wide" }, cancel);
            await table.Insert(new KeyWideRow { Id = "admin", Label = "plain" }, cancel);

            Assert.Equal("wide", (await table.QueryKey("\u0101dmin", cancel))!.Label);
            Assert.Equal("plain", (await table.QueryKey("admin", cancel))!.Label);
            Assert.Equal(1, await table.DeleteKey("\u0101dmin", cancel));
            Assert.Equal("admin", Assert.Single(await table.Query(cancel)).Id);
            await table.DropTableIfExists(cancel);
        }
    }

    [Table("KeyWideRows")]
    public sealed class KeyWideRow
    {
        [Column(Key = KeyType.Key, TypeName = "nvarchar(40)")]
        public string Id { get; set; } = string.Empty;

        [Column(Length = 40)]
        public string Label { get; set; } = string.Empty;
    }
}
