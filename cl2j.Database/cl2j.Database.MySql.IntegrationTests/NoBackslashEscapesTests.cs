using System.Data.Common;
using System.Globalization;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Keys;
using MySqlConnector;
using Xunit;

namespace cl2j.Database.MySql.IntegrationTests
{
    [Table("My_NoBackslash")]
    public sealed class MyNoBackslashRow
    {
        [Column(KeySource = KeySource.Server)]
        public int Id { get; set; }

        [Column(Length = 200)]
        public string Text { get; set; } = string.Empty;

        [Column(Json = true)]
        public List<string> Tags { get; set; } = [];
    }

    /// <summary>
    ///     A bulk insert on a server and a connection string both in <c>NO_BACKSLASH_ESCAPES</c> mode
    ///     (issue #218): the rows are stored, through <c>MySqlBulkCopy</c> and through the batched
    ///     <c>INSERT</c>, whatever backslashes, quotes, tabs and line breaks they hold.
    /// </summary>
    [Collection(MySqlTestGroup.Name)]
    public class NoBackslashEscapesTests(MySqlFixture fixture) : IAsyncLifetime
    {
        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        //What LOAD DATA and an INSERT each read specially: the escape character, the quotes, the
        //separators, \N (NULL in a load), and the empty text.
        private static readonly string[] Texts =
        [
            @"C:\temp\new\table",
            @"two\\slashes and a final one\",
            @"\N",
            @"\0 \b \n \t \r \Z \% \_",
            "it's \"quoted\", with ' and \"",
            "tab\there",
            "line\nbreak\r\nand\rreturn",
            "comma, semicolon; pipe|",
            "",
            "plain",
            "Zoë 焼き",
        ];

        public async ValueTask InitializeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            await fixture.Database.Use(connection).Table<MyNoBackslashRow>().DropTableIfExists(CancellationToken.None);
        }

        public async ValueTask DisposeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            await fixture.Database.Use(connection).Table<MyNoBackslashRow>().DropTableIfExists(CancellationToken.None);
            GC.SuppressFinalize(this);
        }

        //A connection that tells the driver, and a session that tells the server.
        private static async Task<MySqlConnection> OpenNoBackslash(string connectionString)
        {
            var builder = new MySqlConnectionStringBuilder(connectionString) { NoBackslashEscapes = true };
            var connection = new MySqlConnection(builder.ConnectionString);
            await connection.OpenAsync(Cancel);
            await using var command = connection.CreateCommand();
            command.CommandText = "SET SESSION sql_mode = CONCAT(@@sql_mode, ',NO_BACKSLASH_ESCAPES')";
            await command.ExecuteNonQueryAsync(Cancel);
            return connection;
        }

        private static async Task<string> Raw(DbConnection connection, string sql)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            return Convert.ToString(await command.ExecuteScalarAsync(Cancel), CultureInfo.InvariantCulture) ?? "<null>";
        }

        [Theory]
        [InlineData("bulkcopy")]
        [InlineData("batched")]
        public async Task Bulk_insert_stores_the_rows_with_every_character_as_given(string how)
        {
            await using var connection = await OpenNoBackslash(how == "bulkcopy" ? fixture.BulkCopyConnectionString : fixture.ConnectionString);
            var session = fixture.Database.Use(connection);
            await session.Table<MyNoBackslashRow>().CreateTable(Cancel);
            Assert.Contains("NO_BACKSLASH_ESCAPES", await Raw(connection, "SELECT @@SESSION.sql_mode"), StringComparison.Ordinal);

            await session.Table<MyNoBackslashRow>().BulkInsert(Texts.Select(t => new MyNoBackslashRow { Text = t, Tags = [t, @"a\b"] }), Cancel);

            var stored = await session.Table<MyNoBackslashRow>().Query(Cancel);
            Assert.Equal(Texts.Order(StringComparer.Ordinal), stored.Select(r => r.Text).Order(StringComparer.Ordinal));
            Assert.All(stored, r => Assert.Equal([r.Text, @"a\b"], r.Tags));
        }
    }
}
