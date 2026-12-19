using System.Data.Common;
using System.Globalization;
using cl2j.Database.DataAnnotations;
using cl2j.Database.IntegrationTests;
using cl2j.Database.Databases;
using cl2j.Database.Testing.DerivedMySql;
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

            //With everything the library writes after the type: DEFAULT, then NOT NULL.
            [Column(Json = true, Required = true, Default = "(JSON_ARRAY())")]
            public List<string> Labels { get; set; } = [];
        }

        //A lookup table: a two-byte key that nothing else is said about.
        [Table("DerivedCategory")]
        private sealed class DerivedCategory
        {
            public short Id { get; set; }

            [Column(Length = 40)]
            public string Name { get; set; } = string.Empty;
        }

        private static readonly TestTable[] Tables = [TestTable.Of<DerivedDocument>(), TestTable.Of<DerivedCategory>()];

        public async ValueTask InitializeAsync() => await DropAll();

        public async ValueTask DisposeAsync()
        {
            await DropAll();
            GC.SuppressFinalize(this);
        }

        private async Task DropAll()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            foreach (var table in Tables)
                await table.DropIfExists(session, CancellationToken.None);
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
            var session = fixture.Database.Use(connection);
            //For this session only: the pool resets it when the connection goes back.
            await Raw(connection, "SET SESSION default_storage_engine = MyISAM");

            await session.Table<DerivedDocument>().CreateTable(Token);

            Assert.Equal("InnoDB", await Raw(connection,
                "SELECT ENGINE FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'DerivedDocument'"));
        }

        [Fact]
        public void The_engine_is_a_word_of_its_own_in_the_statement()
            => Assert.EndsWith(" ENGINE=InnoDB",
                new DerivedMySqlCommandBuilder().GetCreateTableStatement(typeof(DerivedCategory)).Text, StringComparison.Ordinal);

        [Fact]
        public async Task A_json_column_is_longtext_and_one_with_a_length_stays_a_varchar()
        {
            await using var provider = Services();
            var table = provider.GetRequiredService<IDatabase>().Table<DerivedDocument>();

            await table.CreateTable(Token);
            var id = await table.Insert<int>(new DerivedDocument { Tags = ["b", "a"], Bounded = ["c"], Labels = ["d"] }, Token);

            await using var connection = await fixture.OpenAsync();
            Assert.Equal("longtext", await OfColumn(connection, "DATA_TYPE", "DerivedDocument", "Tags"));
            //The binary collation of MariaDB's alias, not the one of the table.
            Assert.Equal("utf8mb4", await OfColumn(connection, "CHARACTER_SET_NAME", "DerivedDocument", "Tags"));
            Assert.Equal("utf8mb4_bin", await OfColumn(connection, "COLLATION_NAME", "DerivedDocument", "Tags"));
            Assert.Equal("utf8mb4_bin", await OfColumn(connection, "COLLATION_NAME", "DerivedDocument", "Labels"));
            Assert.Equal("NO", await OfColumn(connection, "IS_NULLABLE", "DerivedDocument", "Labels"));
            Assert.Contains("json_array", await OfColumn(connection, "COLUMN_DEFAULT", "DerivedDocument", "Labels"), StringComparison.OrdinalIgnoreCase);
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

            //A bulk insert leaves the key out too. The ids given here are not zero, which the server
            //would number anyway: a key that was sent would be stored as given.
            await table.BulkInsert([new DerivedCategory { Id = 100, Name = "third" }, new DerivedCategory { Id = 200, Name = "fourth" }], Token);

            Assert.Equal(
                [(1, "first"), (2, "second"), (3, "third"), (4, "fourth")],
                (await table.Query(Token)).Select(c => ((int)c.Id, c.Name)).OrderBy(c => c.Item1));

            await using var connection = await fixture.OpenAsync();
            Assert.Equal("smallint", await OfColumn(connection, "DATA_TYPE", "DerivedCategory", "Id"));
            Assert.Equal("auto_increment", await OfColumn(connection, "EXTRA", "DerivedCategory", "Id"));
        }
    }
}
