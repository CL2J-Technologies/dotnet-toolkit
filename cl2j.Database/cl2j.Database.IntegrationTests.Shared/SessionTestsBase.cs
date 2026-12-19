using System.Data;
using System.Data.Common;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using cl2j.Database.Exceptions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using cl2j.Database.Keys;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>What a provider's transaction says about its connection once it has ended.</summary>
    public enum EndedTransaction
    {
        /// <summary><c>Transaction.Connection</c> is <c>null</c>: the session's check sees it.</summary>
        ConnectionCleared,

        /// <summary>Reading <c>Transaction.Connection</c> throws <see cref="ObjectDisposedException"/>: the session's check wraps it.</summary>
        Throws,

        /// <summary>
        ///     <c>Transaction.Connection</c> still names the connection: the provider exposes the end
        ///     only through an exception of its own, which the session wraps.
        /// </summary>
        ConnectionKept,
    }

    /// <summary>
    ///     Sessions on a server: <c>OpenSession</c>, <c>BeginTransaction</c> and <c>Use</c> over a
    ///     connection and a transaction the test opened, as another library would. The database is
    ///     registered through dependency injection, which gives it its own command builder; a session
    ///     needs one.
    /// </summary>
    public abstract class SessionTestsBase(IDatabaseFixture fixture) : IAsyncLifetime
    {
        private ServiceProvider provider = null!;
        private IDatabase database = null!;

        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        /// <summary>
        ///     The isolation level the server reports for the transaction <paramref name="session"/>
        ///     runs in, lower case with words separated by a space; <c>null</c> where the provider
        ///     offers no reliable read of it. The default asks SQL Server.
        /// </summary>
        protected virtual async Task<string?> ReadIsolationLevel(IDatabaseSession session)
        {
            await using var command = session.Connection.CreateCommand();
            command.Transaction = session.Transaction;
            command.CommandText = "SELECT CASE transaction_isolation_level WHEN 1 THEN 'read uncommitted' WHEN 2 THEN 'read committed' "
                + "WHEN 3 THEN 'repeatable read' WHEN 4 THEN 'serializable' WHEN 5 THEN 'snapshot' END "
                + "FROM sys.dm_exec_sessions WHERE session_id = @@SPID";
            return (string?)await command.ExecuteScalarAsync(Cancel);
        }

        /// <summary>
        ///     A count, from another connection, of the committed rows with the id <c>@Id</c>.
        ///     The default is SQL Server's: a plain read there waits for the writing transaction, so it
        ///     skips the rows that transaction holds locked instead.
        /// </summary>
        protected virtual string CommittedCountSql => "SELECT COUNT(*) FROM [SessionRows] WITH (READPAST) WHERE [Id] = @Id";

        /// <summary>What the provider's transaction says about its connection once committed.</summary>
        protected virtual EndedTransaction AfterCommit => EndedTransaction.ConnectionCleared;

        /// <summary>What the provider's transaction says about its connection once disposed.</summary>
        protected virtual EndedTransaction AfterDispose => EndedTransaction.ConnectionCleared;

        public async ValueTask InitializeAsync()
        {
            var services = new ServiceCollection();
            fixture.AddDatabase(services, null, o => o.ConnectionString = fixture.ConnectionString);
            provider = services.BuildServiceProvider();
            database = provider.GetRequiredService<IDatabase>();

            await database.Table<SessionRow>().DropTableIfExists(Cancel);
            await database.Table<SessionRow>().CreateTable(Cancel);
        }

        public async ValueTask DisposeAsync()
        {
            await database.Table<SessionRow>().DropTableIfExists(CancellationToken.None);
            await provider.DisposeAsync();
            GC.SuppressFinalize(this);
        }

        private static SessionRow NewRow(string label) => new() { Id = Guid.NewGuid().ToString("N"), Label = label };

        private Task<SessionRow?> Read(string id) => database.Table<SessionRow>().QueryKey(id, Cancel);

        private async Task<int> CommittedCount(string id)
        {
            await using var connection = await fixture.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = TestSql.Quote(fixture, CommittedCountSql);
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@Id";
            parameter.Value = id;
            command.Parameters.Add(parameter);
            return Convert.ToInt32(await command.ExecuteScalarAsync(Cancel), System.Globalization.CultureInfo.InvariantCulture);
        }

        [Fact]
        [Exercises("IDatabase.OpenSession(CancellationToken)")]
        public async Task An_open_session_writes_without_a_transaction_and_closes_its_connection_when_disposed()
        {
            var row = NewRow("open");

            var session = await database.OpenSession(Cancel);
            var connection = session.Connection;
            Assert.Equal(ConnectionState.Open, connection.State);
            Assert.Null(session.Transaction);
            await session.Table<SessionRow>().Insert(row, Cancel);
            await session.DisposeAsync();

            Assert.NotEqual(ConnectionState.Open, connection.State);
            Assert.Equal("open", (await Read(row.Id))!.Label);
        }

        [Fact]
        [Exercises("IDatabase.BeginTransaction(IsolationLevel, CancellationToken)")]
        [Exercises("IDatabaseSession.Commit(CancellationToken)")]
        public async Task A_committed_transaction_persists_its_rows()
        {
            var row = NewRow("committed");

            await using (var session = await database.BeginTransaction(cancellationToken: Cancel))
            {
                await session.Table<SessionRow>().Insert(row, Cancel);
                await session.Commit(Cancel);
                Assert.Null(session.Transaction);
            }

            Assert.Equal("committed", (await Read(row.Id))!.Label);
        }

        [Fact]
        public async Task Disposing_a_transaction_session_without_commit_rolls_back_and_closes_the_connection()
        {
            var row = NewRow("discarded");
            DbConnection connection;

            await using (var session = await database.BeginTransaction(cancellationToken: Cancel))
            {
                connection = session.Connection;
                await session.Table<SessionRow>().Insert(row, Cancel);
            }

            Assert.NotEqual(ConnectionState.Open, connection.State);
            Assert.Null(await Read(row.Id));
        }

        [Fact]
        [Exercises("IDatabaseSession.Rollback(CancellationToken)")]
        public async Task An_explicit_rollback_discards_every_statement_of_the_transaction()
        {
            var first = NewRow("first");
            var second = NewRow("second");

            await using (var session = await database.BeginTransaction(cancellationToken: Cancel))
            {
                await session.Table<SessionRow>().Insert(first, Cancel);
                await session.Table<SessionRow>().Insert(second, Cancel);
                await session.Table<SessionRow>().UpdateColumn(first, nameof(SessionRow.Label), "changed", Cancel);
                await session.Rollback(Cancel);

                await Assert.ThrowsAsync<InvalidOperationException>(() => session.Table<SessionRow>().Insert(NewRow("late"), Cancel));
            }

            Assert.Null(await Read(first.Id));
            Assert.Null(await Read(second.Id));
        }

        [Fact]
        public async Task The_isolation_level_asked_for_reaches_the_server()
        {
            await using var session = await database.BeginTransaction(IsolationLevel.Serializable, Cancel);

            Assert.Equal(IsolationLevel.Serializable, session.Transaction!.IsolationLevel);
            var reported = await ReadIsolationLevel(session);
            if (reported is not null)
                Assert.Equal("serializable", reported);
        }

        [Fact]
        public async Task The_rows_a_session_table_writes_are_not_seen_from_another_connection_before_commit()
        {
            var row = NewRow("pending");

            await using var session = await database.BeginTransaction(cancellationToken: Cancel);
            await session.Table<SessionRow>().Insert(row, Cancel);
            Assert.Equal("pending", (await session.Table<SessionRow>().QueryKey(row.Id, Cancel))!.Label);

            Assert.Equal(0, await CommittedCount(row.Id));

            await session.Commit(Cancel);

            Assert.Equal(1, await CommittedCount(row.Id));
        }

        [Fact]
        [Exercises("IDatabaseSession.Execute(String, Object, CancellationToken)")]
        [Exercises("IDatabaseSession.Query<T>(String, Object, CancellationToken)")]
        [Exercises("IDatabaseSession.QuerySingle<T>(String, Object, CancellationToken)")]
        public async Task Raw_SQL_on_a_session_takes_its_parameters_and_runs_in_its_transaction()
        {
            var row = NewRow("raw");

            await using (var session = await database.BeginTransaction(cancellationToken: Cancel))
            {
                var insert = TestSql.Quote(fixture, "INSERT INTO [SessionRows] ([Id],[Label]) VALUES (@Id, @Label)");
                var select = TestSql.Quote(fixture, "SELECT [Id],[Label] FROM [SessionRows] WHERE [Label] = @Label");

                Assert.Equal(1, await session.Execute(insert, new { row.Id, row.Label }, Cancel));

                var rows = await session.Query<SessionRow>(select, new { Label = "raw" }, Cancel);
                Assert.Equal([row.Id], rows.Select(r => r.Id));
                Assert.Equal(row.Id, (await session.QuerySingle<SessionRow>(select, new { Label = "raw" }, Cancel))!.Id);
                Assert.Null(await session.QuerySingle<SessionRow>(select, new { Label = "none" }, Cancel));

                await session.Commit(Cancel);
            }

            Assert.Equal("raw", (await Read(row.Id))!.Label);
        }

        [Fact]
        [Exercises("IDatabaseSession.QueryStream<T>(String, Object, CancellationToken)")]
        public async Task QueryStream_on_a_session_reads_the_rows_of_its_transaction()
        {
            var rows = new[] { NewRow("stream"), NewRow("stream"), NewRow("other") };

            await using var session = await database.BeginTransaction(cancellationToken: Cancel);
            await session.Table<SessionRow>().BulkInsert(rows, Cancel);

            var select = TestSql.Quote(fixture, "SELECT [Id],[Label] FROM [SessionRows] WHERE [Label] = @Label");
            var read = new List<string>();
            await foreach (var row in session.QueryStream<SessionRow>(select, new { Label = "stream" }, Cancel))
                read.Add(row.Id);

            Assert.Equal(rows.Take(2).Select(r => r.Id).Order(StringComparer.Ordinal), read.Order(StringComparer.Ordinal));
            Assert.Equal(3, (await session.Table<SessionRow>().Query(Cancel)).Count);
        }

        [Fact]
        public async Task Use_runs_in_the_transaction_the_caller_opened_which_the_caller_then_commits()
        {
            var row = NewRow("used");
            await using var connection = await fixture.OpenAsync();
            await using var transaction = await connection.BeginTransactionAsync(Cancel);

            await using (var session = database.Use(connection, transaction))
            {
                Assert.Same(connection, session.Connection);
                Assert.Same(transaction, session.Transaction);
                await session.Table<SessionRow>().Insert(row, Cancel);
                Assert.Equal(1, await session.Execute(TestSql.Quote(fixture, "UPDATE [SessionRows] SET [Label] = @Label WHERE [Id] = @Id"), new { row.Id, Label = "used again" }, Cancel));
            }

            //Disposing the session committed nothing, rolled nothing back, and left the connection open.
            Assert.Equal(ConnectionState.Open, connection.State);
            Assert.Same(connection, transaction.Connection);
            Assert.Equal(0, await CommittedCount(row.Id));

            await transaction.CommitAsync(Cancel);

            Assert.Equal("used again", (await Read(row.Id))!.Label);
        }

        [Fact]
        public async Task Use_leaves_the_connection_open_after_dispose_and_does_not_attach_the_database_to_it()
        {
            var row = NewRow("kept open");
            await using var connection = await fixture.OpenAsync();
            var on = fixture.Database.Use(connection);

            await using (var session = database.Use(connection))
            {
                await session.Table<SessionRow>().Insert(row, Cancel);
            }

            Assert.Equal(ConnectionState.Open, connection.State);
            Assert.Equal("kept open", (await on.Table<SessionRow>().QueryKey(row.Id, Cancel))!.Label);
        }

        [Fact]
        public async Task A_connection_closed_behind_a_use_session_gives_a_DatabaseException_and_is_not_reopened()
        {
            await using var connection = await fixture.OpenAsync();
            await using var session = database.Use(connection);
            await connection.CloseAsync();

            var thrown = await Assert.ThrowsAsync<DatabaseException>(() => session.Table<SessionRow>().Insert(NewRow("closed"), Cancel));

            Assert.Contains("connection", thrown.Message, StringComparison.Ordinal);
            Assert.Equal(ConnectionState.Closed, connection.State);
        }

        //A session never opens a connection, whether it was closed before Use or behind the session.
        [Fact]
        public async Task A_use_session_over_a_closed_connection_gives_a_DatabaseException_and_never_opens_it()
        {
            await using var connection = await fixture.OpenAsync();
            await connection.CloseAsync();
            await using var session = database.Use(connection);

            var thrown = await Assert.ThrowsAsync<DatabaseException>(() => session.Table<SessionRow>().Insert(NewRow("closed"), Cancel));
            await Assert.ThrowsAsync<DatabaseException>(() => session.Execute("SELECT 1", cancellationToken: Cancel));

            Assert.Contains("connection", thrown.Message, StringComparison.Ordinal);
            Assert.Equal(ConnectionState.Closed, connection.State);
        }

        [Fact]
        public async Task Use_refuses_a_transaction_of_another_connection()
        {
            await using var connection = await fixture.OpenAsync();
            await using var other = await fixture.OpenAsync();
            await using var foreign = await other.BeginTransactionAsync(Cancel);

            var thrown = Assert.Throws<ArgumentException>(() => database.Use(connection, foreign));

            Assert.Equal("transaction", thrown.ParamName);
        }

        [Fact]
        public async Task A_transaction_committed_behind_a_use_session_gives_a_DatabaseException()
        {
            await using var connection = await fixture.OpenAsync();
            await using var transaction = await connection.BeginTransactionAsync(Cancel);
            await using var session = database.Use(connection, transaction);
            await transaction.CommitAsync(Cancel);

            Assert.Equal(AfterCommit, StateOf(transaction));
            var thrown = await Assert.ThrowsAsync<DatabaseException>(() => session.Table<SessionRow>().Insert(NewRow("late"), Cancel));

            Assert.Contains("transaction", thrown.Message, StringComparison.Ordinal);
            if (AfterCommit == EndedTransaction.ConnectionKept)
                Assert.IsType<InvalidOperationException>(thrown.InnerException);
            Assert.Equal(ConnectionState.Open, connection.State);
        }

        //Pins the end of a transaction another library rolls back, as the commit test above pins a
        //commit: the next operation must fail, never run in autocommit.
        [Fact]
        public async Task A_transaction_rolled_back_behind_a_use_session_gives_a_DatabaseException_and_writes_nothing()
        {
            var first = NewRow("before");
            var late = NewRow("late");
            await using var connection = await fixture.OpenAsync();
            await using var transaction = await connection.BeginTransactionAsync(Cancel);
            await using var session = database.Use(connection, transaction);
            await session.Table<SessionRow>().Insert(first, Cancel);
            await transaction.RollbackAsync(Cancel);

            var thrown = await Assert.ThrowsAsync<DatabaseException>(() => session.Table<SessionRow>().Insert(late, Cancel));

            Assert.Contains("transaction", thrown.Message, StringComparison.Ordinal);
            Assert.Equal(ConnectionState.Open, connection.State);
            Assert.Equal(0, await CommittedCount(first.Id));
            Assert.Equal(0, await CommittedCount(late.Id));
        }

        [Fact]
        public async Task A_transaction_disposed_behind_a_use_session_gives_a_DatabaseException()
        {
            await using var connection = await fixture.OpenAsync();
            var transaction = await connection.BeginTransactionAsync(Cancel);
            await using var session = database.Use(connection, transaction);
            await transaction.DisposeAsync();

            Assert.Equal(AfterDispose, StateOf(transaction));
            var thrown = await Assert.ThrowsAsync<DatabaseException>(() => session.Execute(TestSql.Quote(fixture, "DELETE FROM [SessionRows]"), cancellationToken: Cancel));

            Assert.Contains("transaction", thrown.Message, StringComparison.Ordinal);
        }

        private static EndedTransaction StateOf(DbTransaction transaction)
        {
            try
            {
                return transaction.Connection is null ? EndedTransaction.ConnectionCleared : EndedTransaction.ConnectionKept;
            }
            catch (ObjectDisposedException)
            {
                return EndedTransaction.Throws;
            }
        }

        [Fact]
        public async Task Two_databases_of_one_provider_used_over_unattached_connections_each_use_their_own_configuration()
        {
            //Each database describes the class in code with a table and a column of its own. Through
            //Use, over connections the caller opened, each writes and reads its own: the session takes
            //the command builder of its database.
            var services = new ServiceCollection();
            fixture.AddDatabase(services, "session_first", o => o.ConnectionString = fixture.ConnectionString)
                .Entity<SessionIsoItem>(e =>
                {
                    e.Table("SessionFirstItems");
                    e.Column(o => o.Label).Name("FirstLabel");
                });
            fixture.AddDatabase(services, "session_second", o => o.ConnectionString = fixture.ConnectionString)
                .Entity<SessionIsoItem>(e =>
                {
                    e.Table("SessionSecondItems");
                    e.Column(o => o.Label).Name("SecondLabel");
                });
            await using var isolated = services.BuildServiceProvider();
            var first = isolated.GetRequiredKeyedService<IDatabase>("session_first");
            var second = isolated.GetRequiredKeyedService<IDatabase>("session_second");

            try
            {
                foreach (var each in new[] { first, second })
                {
                    await using var connection = await fixture.OpenAsync();
                    await using var session = each.Use(connection);
                    await session.Table<SessionIsoItem>().DropTableIfExists(Cancel);
                    await session.Table<SessionIsoItem>().CreateTable(Cancel);
                }

                await using (var connection = await fixture.OpenAsync())
                {
                    await using var session = first.Use(connection);
                    await session.Table<SessionIsoItem>().Insert(new SessionIsoItem { Label = "first" }, Cancel);
                    Assert.Contains("FirstLabel", await session.Table<SessionIsoItem>().BuildSelectStatement(cancellationToken: Cancel), StringComparison.Ordinal);
                    Assert.Equal(["first"], (await session.Table<SessionIsoItem>().Query(Cancel)).Select(i => i.Label));
                }

                await using (var connection = await fixture.OpenAsync())
                {
                    await using var session = second.Use(connection);
                    await session.Table<SessionIsoItem>().Insert(new SessionIsoItem { Label = "second" }, Cancel);
                    Assert.Contains("SecondLabel", await session.Table<SessionIsoItem>().BuildSelectStatement(cancellationToken: Cancel), StringComparison.Ordinal);
                    Assert.Equal(["second"], (await session.Table<SessionIsoItem>().Query(Cancel)).Select(i => i.Label));
                }

                Assert.Equal(["first"], (await first.Table<SessionIsoItem>().Query(Cancel)).Select(i => i.Label));
                Assert.Equal(["second"], (await second.Table<SessionIsoItem>().Query(Cancel)).Select(i => i.Label));
            }
            finally
            {
                foreach (var each in new[] { first, second })
                    await each.Table<SessionIsoItem>().DropTableIfExists(CancellationToken.None);
            }
        }
    }

    /// <summary>A row of the session tests.</summary>
    [Table("SessionRows")]
    public sealed class SessionRow
    {
        [Column(Name = "Id", IsKey = true, KeySource = KeySource.Caller, Length = 50, KeyGenerator = typeof(StringKeys))]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "Label", Length = 50)]
        public string Label { get; set; } = string.Empty;
    }

    /// <summary>One class, given a table and a column name in code by each of two databases.</summary>
    public sealed class SessionIsoItem
    {
        public int Id { get; set; }

        public string Label { get; set; } = string.Empty;
    }
}
