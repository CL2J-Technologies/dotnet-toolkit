using System.Data.Common;
using System.Transactions;
using cl2j.Database.DataAnnotations;
using cl2j.Database.IntegrationTests;
using cl2j.Database.Keys;
using Npgsql;
using Xunit;

namespace cl2j.Database.PostgreSql.IntegrationTests
{
    /// <summary>
    ///     The second attempt of an upsert that met a duplicate on an index its <c>ON CONFLICT</c>
    ///     does not name. A trigger counts the attempts in a sequence, which no rollback takes back. A deadlock is run again too.
    /// </summary>
    [Collection(PostgreSqlGroup.Name)]
    public class UpsertRetryTests(PostgreSqlFixture fixture) : IAsyncLifetime
    {
        private const string UniqueViolation = "23505";

        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        private Databases.IDatabase Database => fixture.Database;

        public async ValueTask InitializeAsync()
        {
            await Drop();
            await Database.Table<UpsRetried>().CreateTable(Cancel);
            await Execute("""
                CREATE UNIQUE INDEX "ux_UpsRetried_Code" ON "UpsRetried" ("Code");
                CREATE SEQUENCE ups_attempts;
                CREATE FUNCTION ups_count_attempt() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN PERFORM nextval('ups_attempts'); RETURN NEW; END $$;
                CREATE TRIGGER ups_attempt BEFORE INSERT ON "UpsRetried" FOR EACH ROW EXECUTE FUNCTION ups_count_attempt();
                """);
        }

        public async ValueTask DisposeAsync()
        {
            await Drop();
            GC.SuppressFinalize(this);
        }

        private Task Drop()
            => Execute("""DROP TABLE IF EXISTS "UpsRetried"; DROP TABLE IF EXISTS ups_gate; DROP FUNCTION IF EXISTS ups_count_attempt(); DROP SEQUENCE IF EXISTS ups_attempts""");

        private async Task Execute(string sql)
        {
            await using var connection = await fixture.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(CancellationToken.None);
        }

        private async Task<T> Scalar<T>(string sql)
        {
            await using var connection = await fixture.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            return (T)(await command.ExecuteScalarAsync(Cancel))!;
        }

        //The attempts since the row that conflicts was written.
        private async Task<long> Attempts() => await Scalar<long>("SELECT last_value FROM ups_attempts") - 1;

        private async Task Holder() => await Database.Table<UpsRetried>().Insert(new UpsRetried { Id = "z", Code = "c" }, Cancel);

        private static UpsRetried Item => new() { Id = "a", Code = "c" };

        //The trigger takes the row that holds the code away at the second attempt, and at no other.
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task A_duplicate_is_tried_once_more(bool upsert)
        {
            await Holder();
            await Execute("""
                CREATE OR REPLACE FUNCTION ups_count_attempt() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN
                    IF nextval('ups_attempts') = 3 THEN DELETE FROM "UpsRetried" WHERE "Id" = 'z'; END IF;
                    RETURN NEW; END $$
                """);

            if (upsert)
                await Database.Table<UpsRetried>().Upsert(Item, Cancel);
            else
                Assert.True(await Database.Table<UpsRetried>().InsertIfNotExists(Item, Cancel));

            Assert.Equal("a", Assert.Single(await Database.Table<UpsRetried>().Query(Cancel)).Id);
        }

        //Another transaction holds the gate the trigger asks for, then writes the key of the call:
        //each waits for the other. The call, which waited first, is the one the server ends.
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task A_deadlock_is_run_again(bool upsert)
        {
            await using var other = await fixture.OpenAsync();
            await using var transaction = await Gate(other);
            var item = Item;

            var call = upsert
                ? Upserted(item)
                : Database.Table<UpsRetried>().InsertIfNotExists(item, Cancel);
            await Cross(other, transaction);

            //The other transaction wrote the row first: the second run finds it.
            Assert.Equal(upsert, await call);
            Assert.Equal(upsert ? "c" : "held", Assert.Single(await Database.Table<UpsRetried>().Query(Cancel)).Code);

            async Task<bool> Upserted(UpsRetried row)
            {
                await Database.Table<UpsRetried>().Upsert(row, Cancel);
                return true;
            }
        }

        [Fact]
        public async Task A_deadlock_in_the_transaction_of_a_session_reaches_the_caller()
        {
            await using var other = await fixture.OpenAsync();
            await using var transaction = await Gate(other);
            await using var session = await Database.BeginTransaction(cancellationToken: Cancel);

            var call = session.Table<UpsRetried>().Upsert(Item, Cancel);
            await Cross(other, transaction);

            Assert.Equal("40P01", (await Assert.ThrowsAsync<PostgresException>(() => call)).SqlState);
        }

        private async Task<DbTransaction> Gate(DbConnection other)
        {
            await Execute("""
                CREATE TABLE ups_gate (id int PRIMARY KEY, n int NOT NULL);
                INSERT INTO ups_gate VALUES (1, 0);
                CREATE OR REPLACE FUNCTION ups_count_attempt() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN
                    UPDATE ups_gate SET n = n + 1; RETURN NEW; END $$;
                CREATE TRIGGER ups_attempt_after AFTER INSERT ON "UpsRetried" FOR EACH ROW EXECUTE FUNCTION ups_count_attempt();
                DROP TRIGGER ups_attempt ON "UpsRetried";
                """);

            var transaction = await other.BeginTransactionAsync(Cancel);
            await using var lockGate = other.CreateCommand();
            lockGate.CommandText = "UPDATE ups_gate SET n = n";
            await lockGate.ExecuteNonQueryAsync(Cancel);
            return transaction;
        }

        //Once the call waits for the gate: write its key, then commit.
        private async Task Cross(DbConnection other, DbTransaction transaction)
        {
            while (await Scalar<long>("SELECT count(*) FROM pg_stat_activity WHERE wait_event_type = 'Lock'") == 0)
                await Task.Delay(20, Cancel);

            //Without the trigger of the gate, which this transaction holds already.
            await using (var write = other.CreateCommand())
            {
                write.CommandText = """INSERT INTO "UpsRetried" ("Id", "Code") VALUES ('a', 'held')""";
                await write.ExecuteNonQueryAsync(Cancel);
            }

            await transaction.CommitAsync(Cancel);
        }

        [Fact]
        public async Task A_deadlock_every_time_reaches_the_caller_after_five_runs()
        {
            await Execute("""
                CREATE OR REPLACE FUNCTION ups_count_attempt() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN
                    PERFORM nextval('ups_attempts');
                    RAISE EXCEPTION 'deadlock raised by the test' USING ERRCODE = '40P01'; END $$
                """);

            var error = await Assert.ThrowsAsync<PostgresException>(() => Database.Table<UpsRetried>().Upsert(Item, Cancel));

            Assert.Equal("40P01", error.SqlState);
            Assert.Equal(5, await Scalar<long>("SELECT last_value FROM ups_attempts"));
        }

        [Fact]
        public async Task A_value_another_row_holds_fails_after_two_attempts()
        {
            await Holder();

            var error = await Assert.ThrowsAsync<PostgresException>(() => Database.Table<UpsRetried>().Upsert(Item, Cancel));

            Assert.Equal((UniqueViolation, 2L), (error.SqlState, await Attempts()));
        }

        [Fact]
        public async Task A_session_with_no_transaction_tries_once_more_too()
        {
            await Holder();
            await using var session = await Database.OpenSession(Cancel);

            var error = await Assert.ThrowsAsync<PostgresException>(() => session.Table<UpsRetried>().InsertIfNotExists(Item, Cancel));

            Assert.Equal((UniqueViolation, 2L), (error.SqlState, await Attempts()));
        }

        //The server refuses everything after the error: the second run writes nothing, and the error
        //that ended the transaction is the one the caller gets.
        [Fact]
        public async Task A_transaction_begun_by_hand_on_a_session_reports_the_duplicate()
        {
            await Holder();
            await using var session = await Database.OpenSession(Cancel);
            await session.Execute("BEGIN", cancellationToken: Cancel);

            var error = await Assert.ThrowsAsync<PostgresException>(() => session.Table<UpsRetried>().Upsert(Item, Cancel));

            Assert.Equal(UniqueViolation, error.SqlState);
        }

        //A scope that does not flow is no longer current once the call has awaited: it is looked for
        //when the call is made.
        [Fact]
        public async Task An_ambient_transaction_that_does_not_flow_is_not_tried_again()
        {
            await Holder();

            var error = await Task.Run(() =>
            {
                using var scope = new TransactionScope();
                return Assert.Throws<PostgresException>(() => Database.Table<UpsRetried>().Upsert(Item, Cancel).GetAwaiter().GetResult());
            }, Cancel);

            Assert.Equal((UniqueViolation, 1L), (error.SqlState, await Attempts()));
        }

        [Fact]
        public async Task The_transaction_of_a_session_is_not_tried_again()
        {
            await Holder();
            await using var session = await Database.BeginTransaction(cancellationToken: Cancel);

            var error = await Assert.ThrowsAsync<PostgresException>(() => session.Table<UpsRetried>().Upsert(Item, Cancel));

            Assert.Equal((UniqueViolation, 1L), (error.SqlState, await Attempts()));
        }

        [Fact]
        public async Task An_ambient_transaction_is_not_tried_again()
        {
            await Holder();

            using (new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
            {
                var error = await Assert.ThrowsAsync<PostgresException>(() => Database.Table<UpsRetried>().Upsert(Item, Cancel));
                Assert.Equal(UniqueViolation, error.SqlState);
            }

            Assert.Equal(1L, await Attempts());
        }

        //A connection of the caller may be in a transaction the library was not told of: no second
        //attempt, and the caller gets the duplicate that ended it.
        [Fact]
        public async Task A_transaction_the_session_was_not_given_reports_the_duplicate()
        {
            await Holder();
            await using var connection = await fixture.OpenAsync();
            await using var transaction = await connection.BeginTransactionAsync(Cancel);

            var error = await Assert.ThrowsAsync<PostgresException>(() => Database.Use(connection).Table<UpsRetried>().Upsert(Item, Cancel));

            Assert.Equal(UniqueViolation, error.SqlState);
        }
    }

    [Table("UpsRetried")]
    public sealed class UpsRetried
    {
        [Column(IsKey = true, KeySource = KeySource.Caller, Length = 40)]
        public string Id { get; set; } = string.Empty;

        [Column(Length = 40)]
        public string Code { get; set; } = string.Empty;
    }
}
