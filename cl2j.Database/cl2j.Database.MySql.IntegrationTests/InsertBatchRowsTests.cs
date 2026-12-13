using System.Data.Common;
using System.Globalization;
using cl2j.Database.DataAnnotations;
using Xunit;

namespace cl2j.Database.MySql.IntegrationTests
{
    /// <summary>A derived builder says how many rows one statement of the batched bulk insert takes.</summary>
    [Collection(MySqlTestGroup.Name)]
    public class InsertBatchRowsTests(MySqlFixture fixture)
    {
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        private sealed class TwoRowStatements : MySqlCommandBuilder
        {
            protected override int InsertBatchRows => 2;
        }

        [Table("BatchedRow")]
        private sealed class BatchedRow
        {
            [Column(Key = KeyType.Key)]
            public int Id { get; set; }

            public int Position { get; set; }
        }

        [Fact]
        public async Task The_rows_are_sent_in_statements_of_the_size_the_builder_gives()
        {
            await using var connection = await fixture.OpenAsync();
            await connection.DropTableIfExists(typeof(BatchedRow), Token);
            await connection.CreateTable<BatchedRow>();
            var before = await InsertStatements(connection);

            await new TwoRowStatements().BulkInsert(connection, Enumerable.Range(0, 5).Select(i => new BatchedRow { Position = i }), Token);

            //Two rows, two rows, one row.
            Assert.Equal(3, await InsertStatements(connection) - before);
            var stored = await connection.Query<BatchedRow>();
            Assert.Equal(Enumerable.Range(0, 5), stored.Select(r => r.Position).Order());
            await connection.DropTableIfExists(typeof(BatchedRow), Token);
        }

        //The INSERT statements the server has run for this connection.
        private static async Task<long> InsertStatements(DbConnection connection)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "SHOW SESSION STATUS LIKE 'Com_insert'";
            await using var reader = await command.ExecuteReaderAsync(Token);
            Assert.True(await reader.ReadAsync(Token));
            return long.Parse(reader.GetString(1), CultureInfo.InvariantCulture);
        }
    }
}
