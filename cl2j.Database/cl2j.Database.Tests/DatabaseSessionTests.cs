using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using cl2j.Database.Exceptions;
using Microsoft.Extensions.Logging;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     Sessions without a server: ownership of the connection and the transaction, the check that
    ///     runs before each operation in place of opening the connection, argument errors, logging,
    ///     and a session refusing work once disposed. The round trips are in the shared integration
    ///     suite (<c>SessionTestsBase</c>).
    /// </summary>
    public class DatabaseSessionTests
    {
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        //Raw SQL, written as the test provider would write it.
        private const string Sql = "SELECT `Id`, `Label` FROM `sales`.`Parcels` WHERE `Id` = @Id";

        //What ObjectDisposedException names: the public interface, the class being internal.
        private static readonly string SessionName = typeof(IDatabaseSession).FullName!;

        private const string OpenKind = "OpenSession";
        private const string TransactionKind = "BeginTransaction";
        private const string UseKind = "Use";

        public static TheoryData<string> Kinds => [OpenKind, TransactionKind, UseKind];

        //Every operation of a session, its own and those of its table views.
        private static readonly Dictionary<string, Func<IDatabaseSession, Task>> Operations = new()
        {
            ["Query"] = s => s.Query<Parcel>(Sql, new { Id = 3 }, Token),
            ["QuerySingle"] = s => s.QuerySingle<Parcel>(Sql, new { Id = 3 }, Token),
            ["QueryStream"] = s => Drain(s.QueryStream<Parcel>(Sql, new { Id = 3 }, Token)),
            ["Execute"] = s => s.Execute("DELETE FROM `sales`.`Parcels` WHERE `Id` = @Id", new { Id = 3 }, Token),
            ["Table.TableExists"] = s => s.Table<Parcel>().TableExists(Token),
            ["Table.CreateTable"] = s => s.Table<Parcel>().CreateTable(Token),
            ["Table.CreateTableIfRequired"] = s => s.Table<Parcel>().CreateTableIfRequired(Token),
            ["Table.DropTable"] = s => s.Table<Parcel>().DropTable(Token),
            ["Table.DropTableIfExists"] = s => s.Table<Parcel>().DropTableIfExists(Token),
            ["Table.NewKey"] = s => s.Table<SessionKeyed>().NewKey(Token),
            ["Table.NewKeyOfTKey"] = s => s.Table<SessionKeyed>().NewKey<string>(Token),
            ["Table.Insert"] = s => s.Table<Parcel>().Insert(NewParcel(), Token),
            ["Table.InsertReturning"] = s => s.Table<Parcel>().Insert<long>(NewParcel(), Token),
            ["Table.BulkInsert"] = s => s.Table<Parcel>().BulkInsert([NewParcel()], Token),
            ["Table.Update"] = s => s.Table<Parcel>().Update(NewParcel(), Token),
            ["Table.UpdateColumn"] = s => s.Table<Parcel>().UpdateColumn(NewParcel(), "Label", "other", Token),
            ["Table.Delete"] = s => s.Table<Parcel>().Delete(NewParcel(), Token),
            ["Table.DeleteKey"] = s => s.Table<Parcel>().DeleteKey(3, Token),
            ["Table.Query"] = s => s.Table<Parcel>().Query(Token),
            ["Table.QueryFiltered"] = s => s.Table<Parcel>().Query(new { Label = "a" }, Token),
            ["Table.QueryStream"] = s => Drain(s.Table<Parcel>().QueryStream(Token)),
            ["Table.QuerySingle"] = s => s.Table<Parcel>().QuerySingle(new { Label = "a" }, Token),
            ["Table.QueryKey"] = s => s.Table<Parcel>().QueryKey(3, Token),
            ["Table.QueryKeys"] = s => s.Table<Parcel>().QueryKeys([1, 2, 3, 4], Token),
            ["Table.Exists"] = s => s.Table<Parcel>().Exists(new { Label = "a" }, Token),
            ["Table.BuildSelectStatement"] = s => s.Table<Parcel>().BuildSelectStatement("WHERE 1=1", Token),
            ["NamedTable.Insert"] = s => s.Table<Parcel>("Archive", "old").Insert(NewParcel(), Token),
            ["NamedTable.QueryStream"] = s => Drain(s.Table<Parcel>("Archive").QueryStream(Token)),
        };

        //The operations that send a command, and so check the connection and the transaction first.
        private static IEnumerable<string> SendingOperations
            => Operations.Keys.Where(name => name is not ("Table.NewKey" or "Table.NewKeyOfTKey" or "Table.BuildSelectStatement"));

        public static TheoryData<string> OperationNames => [.. Operations.Keys];

        public static TheoryData<string> SendingOperationNames => [.. SendingOperations];

        public static TheoryData<string, string> KindsAndOperations
        {
            get
            {
                var data = new TheoryData<string, string>();
                foreach (var kind in new[] { OpenKind, TransactionKind, UseKind })
                    foreach (var operation in Operations.Keys)
                        data.Add(kind, operation);
                return data;
            }
        }

        public static TheoryData<string, string> KindsAndViewOperations
        {
            get
            {
                var data = new TheoryData<string, string>();
                foreach (var kind in new[] { OpenKind, TransactionKind, UseKind })
                    foreach (var operation in Operations.Keys.Where(name => name.Contains("Table.", StringComparison.Ordinal)))
                        data.Add(kind, operation);
                return data;
            }
        }

        private static Parcel NewParcel() => new() { Id = 3, Label = "a" };

        private static async Task Drain<T>(IAsyncEnumerable<T> rows)
        {
            await foreach (var _ in rows)
            {
            }
        }

        //A session of the given kind on a fresh database; for Use, over a connection and a transaction
        //the test opened, as another library would have.
        private static async Task<(IDatabaseSession Session, SessionConnection Connection)> Start(string kind, SessionDatabase database)
        {
            switch (kind)
            {
                case OpenKind:
                    return (await database.OpenSession(Token), database.Connections.Single());
                case TransactionKind:
                    return (await database.BeginTransaction(cancellationToken: Token), database.Connections.Single());
                default:
                    var connection = new SessionConnection();
                    var transaction = (SessionTransaction)await connection.BeginTransactionAsync(Token);
                    return (database.Use(connection, transaction), connection);
            }
        }

        #region Default members

        [Fact]
        public async Task The_default_session_members_of_IDatabase_throw_NotSupportedException_naming_the_type()
        {
            IDatabase database = new SessionlessDatabase();

            var open = await Assert.ThrowsAsync<NotSupportedException>(() => database.OpenSession(Token));
            var begin = await Assert.ThrowsAsync<NotSupportedException>(() => database.BeginTransaction(IsolationLevel.Serializable, Token));
            var use = Assert.Throws<NotSupportedException>(() => database.Use(new SessionConnection()));

            foreach (var (thrown, member) in new[] { (open, "OpenSession"), (begin, "BeginTransaction"), (use, "Use") })
            {
                Assert.Contains(nameof(SessionlessDatabase), thrown.Message, StringComparison.Ordinal);
                Assert.Contains("IDatabase." + member, thrown.Message, StringComparison.Ordinal);
            }
        }

        [Fact]
        public async Task A_database_built_without_a_command_builder_refuses_sessions_naming_its_type()
        {
            //Its command builder would have to be looked up from the connection: the static fallback
            //the sessions never use.
            var logger = new SessionLogger();
            var database = new LegacyDatabase(logger);

            var open = await Assert.ThrowsAsync<InvalidOperationException>(() => database.OpenSession(Token));
            var begin = await Assert.ThrowsAsync<InvalidOperationException>(() => database.BeginTransaction(cancellationToken: Token));
            var use = Assert.Throws<InvalidOperationException>(() => database.Use(new SessionConnection()));

            Assert.All(new[] { open, begin, use }, thrown => Assert.Contains(nameof(LegacyDatabase), thrown.Message, StringComparison.Ordinal));
            Assert.Equal(0, database.Created);
        }

        #endregion

        #region Use: arguments

        [Fact]
        public void Use_refuses_a_null_connection()
        {
            var database = new SessionDatabase(new SessionCommandBuilder());

            var thrown = Assert.Throws<ArgumentNullException>(() => database.Use(null!));

            Assert.Equal("connection", thrown.ParamName);
        }

        [Fact]
        public async Task Use_refuses_a_transaction_of_another_connection()
        {
            var database = new SessionDatabase(new SessionCommandBuilder());
            var connection = new SessionConnection();
            var other = new SessionConnection();
            var transaction = await other.BeginTransactionAsync(Token);

            var thrown = Assert.Throws<ArgumentException>(() => database.Use(connection, transaction));

            Assert.Equal("transaction", thrown.ParamName);
        }

        [Fact]
        public async Task Use_refuses_a_transaction_that_has_already_ended()
        {
            var database = new SessionDatabase(new SessionCommandBuilder());
            var connection = new SessionConnection();
            var transaction = (SessionTransaction)await connection.BeginTransactionAsync(Token);
            await transaction.CommitAsync(Token);

            var thrown = Assert.Throws<ArgumentException>(() => database.Use(connection, transaction));

            Assert.Equal("transaction", thrown.ParamName);
        }

        [Fact]
        public async Task Use_refuses_a_transaction_that_refuses_to_name_its_connection_with_an_ArgumentException()
        {
            //A provider whose disposed transaction throws when asked its connection.
            var database = new SessionDatabase(new SessionCommandBuilder());
            var connection = new SessionConnection();
            var transaction = (SessionTransaction)await connection.BeginTransactionAsync(Token);
            transaction.ThrowWhenAskedItsConnection = true;

            var thrown = Assert.Throws<ArgumentException>(() => database.Use(connection, transaction));

            Assert.Equal("transaction", thrown.ParamName);
            Assert.IsType<ObjectDisposedException>(thrown.InnerException);
        }

        [Fact]
        public void Use_refuses_a_connection_the_command_builder_of_the_database_does_not_support()
        {
            var database = new SessionDatabase(new SessionCommandBuilder());

            var thrown = Assert.Throws<ArgumentException>(() => database.Use(new UnsupportedConnection()));

            Assert.Equal("connection", thrown.ParamName);
            Assert.Contains(nameof(UnsupportedConnection), thrown.Message, StringComparison.Ordinal);
        }

        #endregion

        #region Ownership

        [Fact]
        public async Task OpenSession_holds_an_open_connection_without_a_transaction_and_closes_it_when_disposed()
        {
            var database = new SessionDatabase(new SessionCommandBuilder());

            var session = await database.OpenSession(Token);
            var connection = database.Connections.Single();

            Assert.Same(connection, session.Connection);
            Assert.Null(session.Transaction);
            Assert.Equal(ConnectionState.Open, connection.State);
            Assert.Null(connection.Begun);

            await session.DisposeAsync();

            Assert.True(connection.WasDisposed);
        }

        [Fact]
        public async Task A_session_opens_a_connection_the_database_hands_over_closed_once_when_it_starts()
        {
            var database = new SessionDatabase(new SessionCommandBuilder()) { ReturnClosed = true };

            await using var session = await database.OpenSession(Token);
            await session.Execute("DELETE FROM `x`", cancellationToken: Token);

            var connection = database.Connections.Single();
            Assert.Equal(ConnectionState.Open, connection.State);
            Assert.Equal(1, connection.OpenCount);
        }

        [Fact]
        public async Task BeginTransaction_begins_a_transaction_at_the_isolation_level_asked_for()
        {
            var database = new SessionDatabase(new SessionCommandBuilder());

            await using var session = await database.BeginTransaction(IsolationLevel.Serializable, Token);

            var connection = database.Connections.Single();
            Assert.Equal(IsolationLevel.Serializable, connection.BegunWith);
            Assert.Same(connection.Begun, session.Transaction);
            Assert.Same(connection, session.Connection);
        }

        [Fact]
        public async Task Commit_commits_and_dispose_then_closes_without_rolling_back()
        {
            var database = new SessionDatabase(new SessionCommandBuilder());
            var session = await database.BeginTransaction(cancellationToken: Token);
            var connection = database.Connections.Single();
            var transaction = connection.Begun!;

            await session.Commit(Token);

            Assert.True(transaction.Committed);
            Assert.Null(session.Transaction);
            Assert.Equal(ConnectionState.Open, connection.State);

            await session.DisposeAsync();

            Assert.False(transaction.RolledBack);
            Assert.True(transaction.Disposed);
            Assert.True(connection.WasDisposed);
        }

        [Fact]
        public async Task Dispose_without_commit_rolls_back_then_closes()
        {
            var database = new SessionDatabase(new SessionCommandBuilder());
            var session = await database.BeginTransaction(cancellationToken: Token);
            var connection = database.Connections.Single();
            var transaction = connection.Begun!;

            await session.DisposeAsync();

            Assert.True(transaction.RolledBack);
            Assert.False(transaction.Committed);
            Assert.True(transaction.Disposed);
            Assert.True(connection.WasDisposed);
        }

        [Fact]
        public async Task Rollback_rolls_back_and_dispose_does_not_roll_back_again()
        {
            var database = new SessionDatabase(new SessionCommandBuilder());
            var session = await database.BeginTransaction(cancellationToken: Token);
            var transaction = database.Connections.Single().Begun!;

            await session.Rollback(Token);

            Assert.Equal(1, transaction.Rollbacks);
            Assert.Null(session.Transaction);

            await session.DisposeAsync();

            Assert.Equal(1, transaction.Rollbacks);
        }

        [Fact]
        public async Task A_rollback_failure_during_dispose_is_logged_at_the_exception_level_and_the_connection_is_still_closed()
        {
            var logger = new SessionLogger();
            var database = new SessionDatabase(new SessionCommandBuilder(), new DatabaseOptions { ExceptionLevel = LogLevel.Warning }, logger);
            var session = await database.BeginTransaction(cancellationToken: Token);
            var connection = database.Connections.Single();
            var transaction = connection.Begun!;
            var failure = new InvalidOperationException("The server is gone.");
            transaction.RollbackFailure = failure;

            await session.DisposeAsync();

            var entry = Assert.Single(logger.Entries);
            Assert.Equal(LogLevel.Warning, entry.Level);
            Assert.Same(failure, entry.Exception);
            Assert.True(transaction.Disposed);
            Assert.True(connection.WasDisposed);
        }

        [Fact]
        public async Task Dispose_attempts_no_rollback_and_logs_nothing_when_the_transaction_has_already_ended()
        {
            //The server rolled it back (a deadlock victim), or a library committed it: the provider
            //has cleared its Connection, a rollback would throw and be logged as a failure.
            var logger = new SessionLogger();
            var database = new SessionDatabase(new SessionCommandBuilder(), logger: logger);
            var session = await database.BeginTransaction(cancellationToken: Token);
            var connection = database.Connections.Single();
            var transaction = connection.Begun!;
            await transaction.CommitAsync(Token);

            await session.DisposeAsync();

            Assert.Equal(0, transaction.Rollbacks);
            Assert.True(transaction.Disposed);
            Assert.True(connection.WasDisposed);
            Assert.Empty(logger.Entries);
        }

        [Fact]
        public async Task Dispose_attempts_no_rollback_when_the_transaction_keeps_its_connection_but_refuses_to_answer()
        {
            var logger = new SessionLogger();
            var database = new SessionDatabase(new SessionCommandBuilder(), logger: logger);
            var session = await database.BeginTransaction(cancellationToken: Token);
            var transaction = database.Connections.Single().Begun!;
            transaction.KeepsItsConnectionWhenEnded = true;
            await transaction.CommitAsync(Token);

            await session.DisposeAsync();

            Assert.Equal(0, transaction.Rollbacks);
            Assert.Empty(logger.Entries);
        }

        [Fact]
        public async Task A_transaction_dispose_that_throws_during_dispose_is_logged_and_does_not_escape()
        {
            var logger = new SessionLogger();
            var database = new SessionDatabase(new SessionCommandBuilder(), new DatabaseOptions { ExceptionLevel = LogLevel.Warning }, logger);
            var session = await database.BeginTransaction(cancellationToken: Token);
            var connection = database.Connections.Single();
            var failure = new InvalidOperationException("The provider cannot dispose it.");
            connection.Begun!.DisposeFailure = failure;

            await session.DisposeAsync();

            var entry = Assert.Single(logger.Entries);
            Assert.Equal(LogLevel.Warning, entry.Level);
            Assert.Same(failure, entry.Exception);
            Assert.True(connection.WasDisposed);
        }

        [Fact]
        public async Task A_use_session_never_closes_commits_or_rolls_back_what_it_was_given()
        {
            var database = new SessionDatabase(new SessionCommandBuilder());
            var connection = new SessionConnection();
            var transaction = (SessionTransaction)await connection.BeginTransactionAsync(Token);

            var session = database.Use(connection, transaction);
            Assert.Same(connection, session.Connection);
            Assert.Same(transaction, session.Transaction);

            await session.Execute("DELETE FROM `x`", cancellationToken: Token);
            await session.DisposeAsync();

            Assert.Equal(ConnectionState.Open, connection.State);
            Assert.False(connection.WasDisposed);
            Assert.False(transaction.Committed);
            Assert.Equal(0, transaction.Rollbacks);
            Assert.False(transaction.Disposed);
            Assert.Same(connection, transaction.Connection);
            Assert.Empty(database.Connections);
        }

        [Fact]
        public async Task A_use_session_without_a_transaction_has_none()
        {
            var database = new SessionDatabase(new SessionCommandBuilder());
            var connection = new SessionConnection();

            await using var session = database.Use(connection);
            await session.Execute("DELETE FROM `x`", cancellationToken: Token);

            Assert.Null(session.Transaction);
            Assert.Null(Assert.Single(connection.Commands).Transaction);
        }

        [Theory]
        [InlineData(OpenKind)]
        [InlineData(UseKind)]
        public async Task Commit_and_Rollback_are_refused_on_a_session_without_a_transaction_of_its_own(string kind)
        {
            var database = new SessionDatabase(new SessionCommandBuilder());
            var (session, connection) = await Start(kind, database);

            await Assert.ThrowsAsync<InvalidOperationException>(() => session.Commit(Token));
            await Assert.ThrowsAsync<InvalidOperationException>(() => session.Rollback(Token));

            Assert.False(connection.Begun?.Committed ?? false);
            Assert.Equal(0, connection.Begun?.Rollbacks ?? 0);
        }

        [Theory]
        [MemberData(nameof(OperationNames))]
        public async Task An_operation_after_Commit_is_refused_because_the_transaction_is_finished(string operation)
        {
            var database = new SessionDatabase(new SessionCommandBuilder());
            await using var session = await database.BeginTransaction(cancellationToken: Token);
            var connection = database.Connections.Single();
            await session.Commit(Token);

            var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => Operations[operation](session));

            Assert.Contains("transaction of this session is finished", thrown.Message, StringComparison.Ordinal);
            Assert.Empty(connection.Commands);
        }

        [Fact]
        public async Task An_operation_Commit_or_Rollback_after_Rollback_is_refused_because_the_transaction_is_finished()
        {
            var database = new SessionDatabase(new SessionCommandBuilder());
            await using var session = await database.BeginTransaction(cancellationToken: Token);
            await session.Rollback(Token);

            var execute = await Assert.ThrowsAsync<InvalidOperationException>(() => session.Execute("DELETE FROM `x`", cancellationToken: Token));
            var commit = await Assert.ThrowsAsync<InvalidOperationException>(() => session.Commit(Token));
            var rollback = await Assert.ThrowsAsync<InvalidOperationException>(() => session.Rollback(Token));

            Assert.All(new[] { execute, commit, rollback }, thrown => Assert.Contains("transaction of this session is finished", thrown.Message, StringComparison.Ordinal));
        }

        [Fact]
        public async Task A_commit_failure_is_logged_at_the_exception_level_and_rethrown()
        {
            var logger = new SessionLogger();
            var database = new SessionDatabase(new SessionCommandBuilder(), new DatabaseOptions { ExceptionLevel = LogLevel.Warning }, logger);
            await using var session = await database.BeginTransaction(cancellationToken: Token);
            var failure = new InvalidOperationException("Deadlock.");
            database.Connections.Single().Begun!.CommitFailure = failure;

            var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => session.Commit(Token));

            Assert.Same(failure, thrown);
            var entry = Assert.Single(logger.Entries);
            Assert.Equal(LogLevel.Warning, entry.Level);
            Assert.Same(failure, entry.Exception);
        }

        #endregion

        #region Opening a session

        [Fact]
        public async Task A_failure_to_open_a_session_is_logged_at_the_exception_level_and_rethrown()
        {
            var logger = new SessionLogger();
            var failure = new InvalidOperationException("No server.");
            var database = new SessionDatabase(new SessionCommandBuilder(), new DatabaseOptions { ExceptionLevel = LogLevel.Warning }, logger) { CreateFailure = failure };

            var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => database.OpenSession(Token));

            Assert.Same(failure, thrown);
            var entry = Assert.Single(logger.Entries);
            Assert.Equal(LogLevel.Warning, entry.Level);
            Assert.Same(failure, entry.Exception);
        }

        [Fact]
        public async Task A_failure_to_begin_the_transaction_closes_the_connection_and_is_logged()
        {
            var logger = new SessionLogger();
            var failure = new InvalidOperationException("No transactions here.");
            var database = new SessionDatabase(new SessionCommandBuilder(), new DatabaseOptions { ExceptionLevel = LogLevel.Warning }, logger) { BeginFailure = failure };

            var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => database.BeginTransaction(cancellationToken: Token));

            Assert.Same(failure, thrown);
            Assert.True(database.Connections.Single().WasDisposed);
            Assert.Same(failure, Assert.Single(logger.Entries).Exception);
        }

        [Fact]
        public async Task A_BeginTransaction_cancelled_once_the_connection_is_made_closes_it_and_logs_nothing()
        {
            var logger = new SessionLogger();
            using var source = new CancellationTokenSource();
            var database = new SessionDatabase(new SessionCommandBuilder(), logger: logger) { AfterCreate = source.Cancel };

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => database.BeginTransaction(cancellationToken: source.Token));

            Assert.True(database.Connections.Single().WasDisposed);
            Assert.Empty(logger.Entries);
        }

        [Fact]
        public async Task An_already_cancelled_token_stops_OpenSession_and_BeginTransaction_before_a_connection_is_made()
        {
            var logger = new SessionLogger();
            var database = new SessionDatabase(new SessionCommandBuilder(), logger: logger);
            var cancelled = new CancellationToken(true);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => database.OpenSession(cancelled));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => database.BeginTransaction(cancellationToken: cancelled));

            Assert.Empty(database.Connections);
            Assert.Empty(logger.Entries);
        }

        #endregion

        #region The check before each operation

        [Theory]
        [MemberData(nameof(SendingOperationNames))]
        public async Task A_use_session_over_a_closed_connection_fails_with_a_DatabaseException_and_never_reopens_it(string operation)
        {
            var database = new SessionDatabase(new SessionCommandBuilder());
            var connection = new SessionConnection();
            await using var session = database.Use(connection);
            connection.Close();

            var thrown = await Assert.ThrowsAsync<DatabaseException>(() => Operations[operation](session));

            Assert.Contains("connection", thrown.Message, StringComparison.Ordinal);
            Assert.Equal(ConnectionState.Closed, connection.State);
            Assert.Equal(0, connection.OpenCount);
            Assert.Empty(connection.Commands);
        }

        [Fact]
        public async Task A_session_whose_own_connection_was_closed_behind_its_back_fails_with_a_DatabaseException()
        {
            var database = new SessionDatabase(new SessionCommandBuilder());
            await using var session = await database.OpenSession(Token);
            var connection = database.Connections.Single();
            connection.Close();

            await Assert.ThrowsAsync<DatabaseException>(() => session.Execute("DELETE FROM `x`", cancellationToken: Token));

            Assert.Equal(0, connection.OpenCount);
            Assert.Equal(ConnectionState.Closed, connection.State);
        }

        [Theory]
        [MemberData(nameof(SendingOperationNames))]
        public async Task A_use_session_whose_transaction_ended_behind_its_back_fails_with_a_DatabaseException(string operation)
        {
            var database = new SessionDatabase(new SessionCommandBuilder());
            var connection = new SessionConnection();
            var transaction = (SessionTransaction)await connection.BeginTransactionAsync(Token);
            await using var session = database.Use(connection, transaction);
            await transaction.CommitAsync(Token);

            var thrown = await Assert.ThrowsAsync<DatabaseException>(() => Operations[operation](session));

            Assert.Contains("transaction", thrown.Message, StringComparison.Ordinal);
            Assert.Empty(connection.Commands);
        }

        [Fact]
        public async Task A_transaction_disposed_behind_the_session_back_that_throws_when_asked_its_connection_gives_a_DatabaseException()
        {
            //A provider whose transaction refuses to say anything once disposed.
            var database = new SessionDatabase(new SessionCommandBuilder());
            var connection = new SessionConnection();
            var transaction = (SessionTransaction)await connection.BeginTransactionAsync(Token);
            await using var session = database.Use(connection, transaction);
            transaction.ThrowWhenAskedItsConnection = true;

            var thrown = await Assert.ThrowsAsync<DatabaseException>(() => session.Execute("DELETE FROM `x`", cancellationToken: Token));

            Assert.IsType<ObjectDisposedException>(thrown.InnerException);
            Assert.Empty(connection.Commands);
        }

        [Theory]
        [MemberData(nameof(SendingOperationNames))]
        public async Task A_transaction_that_keeps_its_connection_once_committed_behind_the_session_back_gives_a_DatabaseException(string operation)
        {
            //As Npgsql's: Connection still names the connection after a commit, and the transaction
            //says it is finished only by refusing to answer.
            var database = new SessionDatabase(new SessionCommandBuilder());
            var connection = new SessionConnection();
            var transaction = (SessionTransaction)await connection.BeginTransactionAsync(Token);
            transaction.KeepsItsConnectionWhenEnded = true;
            await using var session = database.Use(connection, transaction);
            await transaction.CommitAsync(Token);
            Assert.Same(connection, transaction.Connection);

            var thrown = await Assert.ThrowsAsync<DatabaseException>(() => Operations[operation](session));

            Assert.Contains("transaction", thrown.Message, StringComparison.Ordinal);
            Assert.IsType<InvalidOperationException>(thrown.InnerException);
            Assert.Empty(connection.Commands);
        }

        #endregion

        #region Commands, command builder, logging

        [Theory]
        [MemberData(nameof(SendingOperationNames))]
        public async Task Every_command_of_a_transaction_session_carries_its_transaction(string operation)
        {
            var builder = new SessionCommandBuilder();
            var database = new SessionDatabase(builder);
            await using var session = await database.BeginTransaction(cancellationToken: Token);
            var connection = database.Connections.Single();

            await Operations[operation](session);

            if (operation.EndsWith("BulkInsert", StringComparison.Ordinal))
            {
                Assert.Same(connection, builder.LastBulk!.Connection);
                Assert.Same(session.Transaction, builder.LastBulk.Transaction);
            }
            else
            {
                Assert.NotEmpty(connection.Commands);
                Assert.All(connection.Commands, command => Assert.Same(session.Transaction, command.Transaction));
            }
        }

        [Theory]
        [MemberData(nameof(SendingOperationNames))]
        public async Task Every_operation_of_a_use_session_uses_the_command_builder_of_its_database_and_leaves_the_connection_untouched(string operation)
        {
            //The connection was opened by another database, which attached its configuration to it.
            //The session writes with its own database's builder, and the connection keeps the other's.
            var theirs = new SessionCommandBuilder('|');
            var ours = new SessionCommandBuilder('~');
            var other = new SessionDatabase(theirs);
            var connection = (SessionConnection)await other.CreateConnection();
            var database = new SessionDatabase(ours);

            await using var session = database.Use(connection);
            await Operations[operation](session);

            var texts = connection.Commands.Select(c => c.CommandText).ToList();
            Assert.DoesNotContain(texts, text => text.Contains('|', StringComparison.Ordinal));
            Assert.Empty(theirs.Prepared);
            Assert.Null(theirs.LastBulk);
            Assert.True(texts.Exists(text => text.Contains('~', StringComparison.Ordinal)) || ours.Prepared.Count > 0 || ours.LastBulk is not null);
            Assert.True(connection.TryGetDatabaseContext(out var context));
            Assert.Same(theirs, context.CommandBuilder);
        }

        [Fact]
        public async Task Use_does_not_attach_the_database_to_the_connection()
        {
            var database = new SessionDatabase(new SessionCommandBuilder());
            var connection = new SessionConnection();

            await using var session = database.Use(connection);
            Assert.False(connection.TryGetDatabaseContext(out _));

            await session.Table<Parcel>().Insert(NewParcel(), Token);
            await session.Query<Parcel>(Sql, new { Id = 3 }, Token);

            Assert.False(connection.TryGetDatabaseContext(out _));
        }

        [Fact]
        public async Task The_trace_and_the_failures_of_a_use_session_go_to_the_logger_and_levels_of_its_database()
        {
            //Not to the logger of the database the connection came from, nor to the static one.
            var theirs = new SessionLogger();
            var ours = new SessionLogger();
            var other = new SessionDatabase(new SessionCommandBuilder(), new DatabaseOptions { TraceLevel = LogLevel.Information, ExceptionLevel = LogLevel.Information }, theirs);
            var connection = (SessionConnection)await other.CreateConnection();
            var database = new SessionDatabase(new SessionCommandBuilder(), new DatabaseOptions { TraceLevel = LogLevel.Warning, ExceptionLevel = LogLevel.Error }, ours);

            await using var session = database.Use(connection);
            await session.Table<Parcel>().Insert(NewParcel(), Token);
            connection.Close();
            await Assert.ThrowsAsync<DatabaseException>(() => session.Execute("DELETE FROM `x`", cancellationToken: Token));

            Assert.Empty(theirs.Entries);
            Assert.Collection(ours.Entries,
                trace => Assert.Equal(LogLevel.Warning, trace.Level),
                failure =>
                {
                    Assert.Equal(LogLevel.Error, failure.Level);
                    Assert.IsType<DatabaseException>(failure.Exception);
                });
        }

        [Theory]
        [MemberData(nameof(SendingOperationNames))]
        public async Task A_failure_of_a_session_operation_is_logged_at_the_exception_level_and_rethrown(string operation)
        {
            var logger = new SessionLogger();
            var database = new SessionDatabase(new SessionCommandBuilder(), new DatabaseOptions { ExceptionLevel = LogLevel.Warning }, logger);
            await using var session = await database.OpenSession(Token);
            database.Connections.Single().Close();

            var thrown = await Assert.ThrowsAsync<DatabaseException>(() => Operations[operation](session));

            var entry = Assert.Single(logger.Entries);
            Assert.Equal(LogLevel.Warning, entry.Level);
            Assert.Same(thrown, entry.Exception);
            Assert.Contains("Exception thrown", entry.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task A_raw_query_of_a_session_is_traced_as_the_database_traces_it()
        {
            var logger = new SessionLogger();
            var database = new SessionDatabase(new SessionCommandBuilder(), new DatabaseOptions { TraceLevel = LogLevel.Information }, logger);
            await using var session = await database.OpenSession(Token);

            var rows = await session.Query<Parcel>(Sql, new { Id = 3 }, Token);

            Assert.Empty(rows);
            var entry = Assert.Single(logger.Entries);
            Assert.Equal(LogLevel.Information, entry.Level);
            Assert.StartsWith("GetAll<Parcel>(", entry.Message, StringComparison.Ordinal);
            Assert.Contains("-> 0 [", entry.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task A_cancelled_session_operation_is_not_logged_as_a_failure()
        {
            var logger = new SessionLogger();
            var database = new SessionDatabase(new SessionCommandBuilder(), logger: logger);
            await using var session = await database.OpenSession(Token);
            database.Connections.Single().Close();
            var cancelled = new CancellationToken(true);

            await Assert.ThrowsAnyAsync<Exception>(() => session.Execute("DELETE FROM `x`", cancellationToken: cancelled));
            await Assert.ThrowsAnyAsync<Exception>(() => Drain(session.QueryStream<Parcel>(Sql, cancellationToken: cancelled)));
            await Assert.ThrowsAnyAsync<Exception>(() => session.Table<Parcel>().Insert(NewParcel(), cancelled));

            Assert.Empty(logger.Entries);
        }

        [Fact]
        public async Task A_stream_of_a_session_left_early_releases_its_reader_and_keeps_the_connection()
        {
            var database = new SessionDatabase(new SessionCommandBuilder());
            await using var session = await database.OpenSession(Token);
            var connection = database.Connections.Single();
            connection.Inner.ReaderShape = ParcelRows(3);

            var read = new List<int>();
            await foreach (var parcel in session.QueryStream<Parcel>(Sql, cancellationToken: Token))
            {
                read.Add(parcel.Id);
                break;
            }

            Assert.Equal([1], read);
            Assert.Equal(ConnectionState.Open, connection.State);
            Assert.Equal(1, await session.Execute("DELETE FROM `x`", cancellationToken: Token));
        }

        [Fact]
        public async Task The_raw_operations_of_a_session_return_what_the_server_answered()
        {
            var database = new SessionDatabase(new SessionCommandBuilder());
            await using var session = await database.OpenSession(Token);
            database.Connections.Single().Inner.ReaderShape = ParcelRows(2);

            Assert.Equal([1, 2], (await session.Query<Parcel>(Sql, new { Id = 3 }, Token)).Select(p => p.Id));
            Assert.Equal(1, (await session.QuerySingle<Parcel>(Sql, new { Id = 3 }, Token))!.Id);
            Assert.Equal(1, await session.Execute("DELETE FROM `x`", new { Id = 3 }, Token));
            var streamed = new List<int>();
            await foreach (var parcel in session.QueryStream<Parcel>(Sql, new { Id = 3 }, Token))
                streamed.Add(parcel.Id);
            Assert.Equal([1, 2], streamed);
        }

        private static DataTable ParcelRows(int count)
        {
            var table = new DataTable();
            table.Columns.Add("Id", typeof(int));
            table.Columns.Add("Label", typeof(string));
            for (var i = 1; i <= count; i++)
                table.Rows.Add(i, "p" + i);
            return table;
        }

        #endregion

        #region Disposed

        [Theory]
        [MemberData(nameof(KindsAndOperations))]
        public async Task Every_operation_of_a_disposed_session_throws_ObjectDisposedException_naming_the_session(string kind, string operation)
        {
            var database = new SessionDatabase(new SessionCommandBuilder());
            var (session, connection) = await Start(kind, database);
            var commands = connection.Commands.Count;

            await session.DisposeAsync();

            var thrown = await Assert.ThrowsAsync<ObjectDisposedException>(() => Operations[operation](session));
            Assert.Equal(SessionName, thrown.ObjectName);
            Assert.Equal(commands, connection.Commands.Count);
        }

        [Theory]
        [MemberData(nameof(Kinds))]
        public async Task Commit_Rollback_and_Table_of_a_disposed_session_throw_ObjectDisposedException(string kind)
        {
            var database = new SessionDatabase(new SessionCommandBuilder());
            var (session, _) = await Start(kind, database);

            await session.DisposeAsync();

            Assert.Equal(SessionName, (await Assert.ThrowsAsync<ObjectDisposedException>(() => session.Commit(Token))).ObjectName);
            Assert.Equal(SessionName, (await Assert.ThrowsAsync<ObjectDisposedException>(() => session.Rollback(Token))).ObjectName);
            Assert.Equal(SessionName, Assert.Throws<ObjectDisposedException>(() => session.Table<Parcel>()).ObjectName);
            Assert.Equal(SessionName, Assert.Throws<ObjectDisposedException>(() => session.Table<Parcel>("Archive")).ObjectName);
        }

        [Theory]
        [MemberData(nameof(Kinds))]
        public async Task A_second_dispose_does_nothing(string kind)
        {
            var database = new SessionDatabase(new SessionCommandBuilder());
            var (session, connection) = await Start(kind, database);
            var transaction = connection.Begun;

            await session.DisposeAsync();
            var disposals = connection.Disposals;
            await session.DisposeAsync();

            Assert.Equal(disposals, connection.Disposals);
            Assert.Equal(kind == TransactionKind ? 1 : 0, transaction?.Rollbacks ?? 0);
            Assert.Equal(kind == TransactionKind ? 1 : 0, transaction?.Disposals ?? 0);
        }

        [Theory]
        [MemberData(nameof(KindsAndViewOperations))]
        public async Task A_view_made_before_dispose_throws_ObjectDisposedException_when_used_after(string kind, string operation)
        {
            var database = new SessionDatabase(new SessionCommandBuilder());
            var (session, connection) = await Start(kind, database);
            var view = new ViewSession(session);
            var commands = connection.Commands.Count;

            await session.DisposeAsync();

            var thrown = await Assert.ThrowsAsync<ObjectDisposedException>(() => Operations[operation](view));
            Assert.Equal(SessionName, thrown.ObjectName);
            Assert.Equal(commands, connection.Commands.Count);
        }

        [Fact]
        public async Task Disposing_a_use_session_only_marks_it_disposed()
        {
            var database = new SessionDatabase(new SessionCommandBuilder());
            var connection = new SessionConnection();
            var transaction = (SessionTransaction)await connection.BeginTransactionAsync(Token);
            var session = database.Use(connection, transaction);

            await session.DisposeAsync();
            await session.DisposeAsync();

            Assert.Equal(0, connection.Disposals);
            Assert.Equal(ConnectionState.Open, connection.State);
            Assert.Equal(0, transaction.Rollbacks);
            Assert.False(transaction.Committed);
            Assert.Equal(0, transaction.Disposals);
            await Assert.ThrowsAsync<ObjectDisposedException>(() => session.Execute("DELETE FROM `x`", cancellationToken: Token));
        }

        #endregion

        #region Doubles

        /// <summary>
        ///     Hands out the views of a session made before it was disposed: each call to
        ///     <c>Table</c> returns the view the session made when this wrapper was built.
        /// </summary>
        private sealed class ViewSession(IDatabaseSession session) : IDatabaseSession
        {
            private readonly DatabaseTable<Parcel> parcels = session.Table<Parcel>();
            private readonly DatabaseTable<Parcel> archive = session.Table<Parcel>("Archive", "old");
            private readonly DatabaseTable<SessionKeyed> keyed = session.Table<SessionKeyed>();

            public DbConnection Connection => session.Connection;
            public DbTransaction? Transaction => session.Transaction;

            public DatabaseTable<T> Table<T>() => (DatabaseTable<T>)(typeof(T) == typeof(Parcel) ? parcels : (object)keyed);
            public DatabaseTable<T> Table<T>(string name, string? schema = null) => (DatabaseTable<T>)(object)archive;

            public Task<List<T>> Query<T>(string sql, object? param = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task<T?> QuerySingle<T>(string sql, object? param = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public IAsyncEnumerable<T> QueryStream<T>(string sql, object? param = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task<int> Execute(string sql, object? param = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task Commit(CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task Rollback(CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public SqlStatement Sql(ref SqlInterpolatedStringHandler sql) => throw new NotSupportedException();
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }

        internal sealed record SessionLogEntry(LogLevel Level, Exception? Exception, string Message);

        internal sealed class SessionLogger : ILogger
        {
            public List<SessionLogEntry> Entries { get; } = [];

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => Entries.Add(new SessionLogEntry(logLevel, exception, formatter(state, exception)));
        }

        /// <summary>The test provider, which also takes the connections of these tests.</summary>
        private sealed class SessionCommandBuilder(char quote = '`') : TestProviderCommandBuilder
        {
            public override bool Support(DbConnection connection) => connection is SessionConnection || base.Support(connection);

            protected override string QuoteIdentifier(string name) => quote + name + quote;
        }

        /// <summary>A database with a command builder, whose connections are attached to it as a provider's are.</summary>
        private sealed class SessionDatabase(ICommandBuilder commandBuilder, DatabaseOptions? options = null, ILogger? logger = null)
            : BaseDatabase(commandBuilder, options ?? new DatabaseOptions(), logger ?? new SessionLogger())
        {
            public List<SessionConnection> Connections { get; } = [];

            /// <summary>Hands the connection over closed, as a database whose CreateConnection does not open it.</summary>
            public bool ReturnClosed { get; init; }

            public Exception? CreateFailure { get; init; }

            public Exception? BeginFailure { get; init; }

            /// <summary>Runs once the connection is made, as a caller cancelling while it waits would.</summary>
            public Action? AfterCreate { get; init; }

            public override Task<DbConnection> CreateConnection()
            {
                if (CreateFailure is not null)
                    throw CreateFailure;

                var connection = new SessionConnection { BeginFailure = BeginFailure };
                if (ReturnClosed)
                    connection.Close();
                Connections.Add(connection);
                AfterCreate?.Invoke();
                return Task.FromResult(Attach(connection));
            }
        }

        /// <summary>A database built without a command builder, on the static configuration.</summary>
        private sealed class LegacyDatabase(ILogger logger) : BaseDatabase(new DatabaseOptions(), logger)
        {
            public int Created { get; private set; }

            public override Task<DbConnection> CreateConnection()
            {
                ++Created;
                return Task.FromResult<DbConnection>(new SessionConnection());
            }
        }

        /// <summary>An implementation of <see cref="IDatabase"/> written before sessions existed.</summary>
        private sealed class SessionlessDatabase : IDatabase
        {
            public Task<DbConnection> CreateConnection() => throw new NotSupportedException();
            public Task<int> Execute(string sql, object? param = null) => throw new NotSupportedException();
            public Task<string> NewKey<T>() => throw new NotSupportedException();
            public Task<T> Insert<T>(T t) where T : class => throw new NotSupportedException();
            public Task<T> Update<T>(T t) where T : class => throw new NotSupportedException();
            public Task Update<T, TValue>(T t, string columnName, TValue value) where T : class => throw new NotSupportedException();
            public Task DeleteKey<T>(object key) where T : class => throw new NotSupportedException();
            public Task<string> BuildSelectStatement<T>(string? sqlStatement = null) => throw new NotSupportedException();
            public Task<List<T>> Query<T>() => throw new NotSupportedException();
            public Task<List<T>> Query<T>(string sql, object? param = null) => throw new NotSupportedException();
            public Task<List<T>> Query<T>(object? param) => throw new NotSupportedException();
            public Task<T?> QuerySingle<T>(string sql, object? param = null) => throw new NotSupportedException();
            public Task<T?> QuerySingle<T>(object param) => throw new NotSupportedException();
            public Task<List<T>> QueryKeys<T>(IEnumerable<string> keys) => throw new NotSupportedException();
            public Task<bool> Exists<T>(object param) => throw new NotSupportedException();
        }

        /// <summary>
        ///     A connection that begins transactions, counts how often it is opened and disposed, and
        ///     runs its commands on a recording connection.
        /// </summary>
        internal sealed class SessionConnection : DbConnection
        {
            public RecordingDbConnection Inner { get; } = new() { ScalarResult = 1 };

            public List<RecordingDbCommand> Commands => Inner.Commands;

            public int OpenCount { get; private set; }

            public int Disposals { get; private set; }

            public bool WasDisposed => Disposals > 0;

            public Exception? BeginFailure { get; init; }

            public SessionTransaction? Begun { get; private set; }

            public IsolationLevel? BegunWith { get; private set; }

            [AllowNull]
            public override string ConnectionString { get => Inner.ConnectionString; set => Inner.ConnectionString = value; }

            public override string Database => string.Empty;
            public override string DataSource => string.Empty;
            public override string ServerVersion => string.Empty;
            public override ConnectionState State => Inner.State;

            public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();

            public override void Close() => Inner.Close();

            public override void Open()
            {
                ++OpenCount;
                Inner.Open();
            }

            protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
            {
                if (BeginFailure is not null)
                    throw BeginFailure;

                BegunWith = isolationLevel;
                return Begun = new SessionTransaction(this, isolationLevel);
            }

            protected override DbCommand CreateDbCommand() => Inner.CreateCommand();

            protected override void Dispose(bool disposing)
            {
                ++Disposals;
                Inner.Close();
                base.Dispose(disposing);
            }
        }

        /// <summary>
        ///     A transaction that, like the providers' own, lets go of its connection once committed or
        ///     rolled back.
        /// </summary>
        internal sealed class SessionTransaction(DbConnection connection, IsolationLevel isolationLevel) : DbTransaction
        {
            private DbConnection? attached = connection;

            public bool Committed { get; private set; }

            public int Rollbacks { get; private set; }

            public bool RolledBack => Rollbacks > 0;

            public int Disposals { get; private set; }

            public bool Disposed => Disposals > 0;

            public Exception? CommitFailure { get; set; }

            public Exception? RollbackFailure { get; set; }

            public Exception? DisposeFailure { get; set; }

            /// <summary>As a provider whose disposed transaction throws when asked anything.</summary>
            public bool ThrowWhenAskedItsConnection { get; set; }

            /// <summary>
            ///     As a provider whose transaction keeps its connection once committed or rolled back,
            ///     and refuses to give its isolation level then.
            /// </summary>
            public bool KeepsItsConnectionWhenEnded { get; set; }

            private bool ended;

            public override IsolationLevel IsolationLevel
                => ended && KeepsItsConnectionWhenEnded ? throw new InvalidOperationException("This transaction has completed; it is no longer usable.") : isolationLevel;

            protected override DbConnection? DbConnection
                => ThrowWhenAskedItsConnection ? throw new ObjectDisposedException(nameof(SessionTransaction)) : attached;

            public override void Commit()
            {
                if (CommitFailure is not null)
                    throw CommitFailure;

                Committed = true;
                End();
            }

            public override void Rollback()
            {
                ++Rollbacks;
                if (RollbackFailure is not null)
                    throw RollbackFailure;

                End();
            }

            protected override void Dispose(bool disposing)
            {
                ++Disposals;
                if (DisposeFailure is not null)
                    throw DisposeFailure;

                base.Dispose(disposing);
            }

            private void End()
            {
                ended = true;
                if (!KeepsItsConnectionWhenEnded)
                    attached = null;
            }
        }

        [Table("SessionKeyed")]
        internal sealed class SessionKeyed
        {
            [Column(Key = KeyType.SelfGeneratedKey, Length = 40)]
            public string Id { get; set; } = string.Empty;
        }

        #endregion
    }
}
