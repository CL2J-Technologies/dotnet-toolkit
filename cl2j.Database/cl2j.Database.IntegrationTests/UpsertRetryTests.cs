using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using cl2j.Database.Keys;
using Microsoft.Data.SqlClient;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     The second run of an upsert the server ended to break a deadlock. A trigger asks for a
    ///     row another transaction holds, which then writes the key of the call.
    /// </summary>
    [Collection(SqlServerCollection.Name)]
    public class UpsertRetryTests(SqlServerFixture fixture) : IAsyncLifetime
    {
        private const int Deadlock = 1205;

        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        private IDatabase Database => fixture.Database;

        public async ValueTask InitializeAsync()
        {
            await Drop();
            await Database.Table<UpsVictim>().CreateTable(Cancel);
            await Execute("CREATE TABLE ups_gate (id int PRIMARY KEY, n int NOT NULL); INSERT INTO ups_gate VALUES (1, 0);");
            await Execute("CREATE TABLE ups_before (n int NOT NULL);");
            await Execute("CREATE TRIGGER ups_gated ON UpsVictims AFTER INSERT AS IF APP_NAME() <> 'holder' UPDATE ups_gate SET n = n + 1;");
        }

        public async ValueTask DisposeAsync()
        {
            await Drop();
            GC.SuppressFinalize(this);
        }

        private Task Drop() => Execute("DROP TABLE IF EXISTS UpsVictims; DROP TABLE IF EXISTS ups_gate; DROP TABLE IF EXISTS ups_before;");

        private async Task Execute(string sql)
        {
            await using var connection = await fixture.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(CancellationToken.None);
        }

        private static UpsVictim Item => new() { Id = "a", Code = "c" };

        //The other transaction: it holds the gate, and the server ends the call rather than it.
        private async Task<(SqlConnection Connection, SqlTransaction Transaction)> Gate()
        {
            var connection = new SqlConnection(new SqlConnectionStringBuilder(fixture.ConnectionString) { ApplicationName = "holder", Pooling = false }.ConnectionString);
            await connection.OpenAsync(Cancel);
            var transaction = (SqlTransaction)await connection.BeginTransactionAsync(Cancel);
            await using var command = new SqlCommand("SET DEADLOCK_PRIORITY HIGH; UPDATE ups_gate SET n = n;", connection, transaction);
            await command.ExecuteNonQueryAsync(Cancel);
            return (connection, transaction);
        }

        //Once the call waits for the gate: write its key, then commit.
        private async Task Cross(SqlConnection connection, SqlTransaction transaction)
        {
            await using (var watcher = await fixture.OpenAsync())
            await using (var blocked = watcher.CreateCommand())
            {
                blocked.CommandText = "SELECT COUNT(*) FROM sys.dm_exec_requests WHERE blocking_session_id <> 0";
                while ((int)(await blocked.ExecuteScalarAsync(Cancel))! == 0)
                    await Task.Delay(20, Cancel);
            }

            await using (var write = new SqlCommand("INSERT INTO UpsVictims (Id, Code) VALUES ('a', 'held')", connection, transaction))
                await write.ExecuteNonQueryAsync(Cancel);

            await transaction.CommitAsync(Cancel);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task A_deadlock_is_run_again(bool upsert)
        {
            var (connection, transaction) = await Gate();
            await using var other = connection;

            var call = upsert
                ? Upserted()
                : Database.Table<UpsVictim>().InsertIfNotExists(Item, Cancel);
            await Cross(connection, transaction);

            //The other transaction wrote the row first: the second run finds it.
            Assert.Equal(upsert, await call);
            Assert.Equal(upsert ? "c" : "held", Assert.Single(await Database.Table<UpsVictim>().Query(Cancel)).Code);

            async Task<bool> Upserted()
            {
                await Database.Table<UpsVictim>().Upsert(Item, Cancel);
                return true;
            }
        }

        [Fact]
        public async Task A_deadlock_in_the_transaction_of_a_session_reaches_the_caller()
        {
            var (connection, transaction) = await Gate();
            await using var other = connection;
            await using var session = await Database.BeginTransaction(cancellationToken: Cancel);

            var call = session.Table<UpsVictim>().Upsert(Item, Cancel);
            await Cross(connection, transaction);

            Assert.Equal(Deadlock, (await Assert.ThrowsAsync<SqlException>(() => call)).Number);
        }

        //The connection of a session can be in a transaction begun by hand, which the deadlock ends:
        //a second run would write outside it.
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task A_deadlock_on_a_session_reaches_the_caller(bool begunByHand)
        {
            var (connection, transaction) = await Gate();
            await using var other = connection;
            await using var session = await Database.OpenSession(Cancel);
            if (begunByHand)
                await session.Execute("BEGIN TRANSACTION; INSERT INTO ups_before VALUES (1);", cancellationToken: Cancel);

            var call = session.Table<UpsVictim>().Upsert(Item, Cancel);
            await Cross(connection, transaction);

            Assert.Equal(Deadlock, (await Assert.ThrowsAsync<SqlException>(() => call)).Number);
            //Neither the write made before the call, which the deadlock took back, nor one of the call.
            Assert.Equal(0, await Database.QuerySingle<int>("SELECT COUNT(*) FROM ups_before", cancellationToken: Cancel));
            Assert.Equal("held", Assert.Single(await Database.Table<UpsVictim>().Query(Cancel)).Code);
        }

        //The connection may be in a transaction the library was not told of, which the deadlock
        //ended: a second run would write outside it.
        [Fact]
        public async Task A_deadlock_on_a_connection_of_the_caller_reaches_the_caller()
        {
            var (connection, transaction) = await Gate();
            await using var other = connection;
            await using var mine = await fixture.OpenAsync();

            var call = Database.Use(mine).Table<UpsVictim>().Upsert(Item, Cancel);
            await Cross(connection, transaction);

            Assert.Equal(Deadlock, (await Assert.ThrowsAsync<SqlException>(() => call)).Number);
        }
    }

    [Table("UpsVictims")]
    public sealed class UpsVictim
    {
        [Column(IsKey = true, KeySource = KeySource.Caller, Length = 40)]
        public string Id { get; set; } = string.Empty;

        [Column(Length = 40)]
        public string Code { get; set; } = string.Empty;
    }
}
