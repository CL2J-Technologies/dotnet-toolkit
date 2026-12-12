using System.Data.Common;
using System.Globalization;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cl2j.Database.MySql.IntegrationTests
{
    /// <summary>
    ///     Each override of <c>DerivedMySqlCommandBuilder</c>, seen on the server: what the catalog
    ///     says of the table it created, and the key it read back.
    /// </summary>
    [Collection(MySqlTestGroup.Name)]
    public class DerivedMySqlOverridesTests(MySqlFixture fixture) : IAsyncLifetime
    {
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        [Table("DerivedDocument")]
        private sealed class DerivedDocument
        {
            public int Id { get; set; }

            [Column(Json = true)]
            public List<string> Tags { get; set; } = [];

            [Column(Json = true, Length = 200)]
            public List<string> Bounded { get; set; } = [];
        }

        //A lookup table: a two-byte key that nothing else is said about.
        [Table("DerivedCategory")]
        private sealed class DerivedCategory
        {
            public short Id { get; set; }

            [Column(Length = 40)]
            public string Name { get; set; } = string.Empty;
        }

        private static readonly Type[] Tables = [typeof(DerivedDocument), typeof(DerivedCategory)];

        public async ValueTask InitializeAsync() => await DropAll();

        public async ValueTask DisposeAsync()
        {
            await DropAll();
            GC.SuppressFinalize(this);
        }

        private async Task DropAll()
        {
            await using var connection = await fixture.OpenAsync();
            foreach (var table in Tables)
                await connection.DropTableIfExists(table, CancellationToken.None);
        }

        private static async Task<string> Raw(DbConnection connection, string sql)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            return Convert.ToString(await command.ExecuteScalarAsync(Token), CultureInfo.InvariantCulture) ?? "<null>";
        }

        private static Task<string> OfColumn(DbConnection connection, string what, string table, string column)
            => Raw(connection, $"SELECT {what} FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = '{table}' AND COLUMN_NAME = '{column}'");

        private ServiceProvider Services()
        {
            var services = new ServiceCollection();
            fixture.AddDatabase(services, null, o => o.ConnectionString = fixture.ConnectionString);
            return services.BuildServiceProvider();
        }

        [Fact]
        public async Task A_table_is_created_as_InnoDB_whatever_the_default_engine_of_the_server()
        {
            await using var connection = await fixture.OpenAsync();
            //For this session only: the pool resets it when the connection goes back.
            await Raw(connection, "SET SESSION default_storage_engine = MyISAM");

            await connection.CreateTable<DerivedDocument>();

            Assert.Equal("InnoDB", await Raw(connection,
                "SELECT ENGINE FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'DerivedDocument'"));
        }

        [Fact]
        public async Task A_json_column_is_longtext_and_one_with_a_length_stays_a_varchar()
        {
            await using var provider = Services();
            var table = provider.GetRequiredService<IDatabase>().Table<DerivedDocument>();

            await table.CreateTable(Token);
            var id = await table.Insert<int>(new DerivedDocument { Tags = ["b", "a"], Bounded = ["c"] }, Token);

            await using var connection = await fixture.OpenAsync();
            Assert.Equal("longtext", await OfColumn(connection, "DATA_TYPE", "DerivedDocument", "Tags"));
            Assert.Equal("varchar", await OfColumn(connection, "DATA_TYPE", "DerivedDocument", "Bounded"));
            Assert.Equal(["b", "a"], (await table.QueryKey(id, Token))!.Tags);
        }

        [Fact]
        public async Task A_short_key_is_numbered_by_the_server_and_read_back()
        {
            await using var provider = Services();
            var table = provider.GetRequiredService<IDatabase>().Table<DerivedCategory>();
            await table.CreateTable(Token);

            var first = new DerivedCategory { Name = "first" };
            var second = new DerivedCategory { Name = "second" };
            await table.Insert(first, Token);
            await table.Insert(second, Token);

            Assert.Equal((short)1, first.Id);
            Assert.Equal((short)2, second.Id);
            Assert.Equal("second", (await table.QueryKey(second.Id, Token))!.Name);

            await using var connection = await fixture.OpenAsync();
            Assert.Equal("smallint", await OfColumn(connection, "DATA_TYPE", "DerivedCategory", "Id"));
            Assert.Equal("auto_increment", await OfColumn(connection, "EXTRA", "DerivedCategory", "Id"));
        }
    }
}
