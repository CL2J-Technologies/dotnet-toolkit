using System.Data;
using System.Data.Common;
using System.Diagnostics;
using cl2j.Database.Descriptors;
using cl2j.Database.Exceptions;

namespace cl2j.Database.Databases
{
    /// <summary>
    ///     The one implementation of <see cref="IDatabaseSession"/>. Its operations, and those of its
    ///     table views, run through one <see cref="OperationContext"/> made from the configuration of
    ///     its database (never one looked up from the connection), whose check runs before each
    ///     operation in place of opening the connection.
    /// </summary>
    internal sealed class DatabaseSession : IDatabaseSession, ISqlTarget
    {
        private const string FinishedMessage = "The transaction of this session is finished: it was committed or rolled back. Begin another session for further work.";

        private const string EndedMessage = "The transaction of this session has ended outside the session (committed, rolled back or disposed by another holder, or rolled back by the server): an operation would run outside it.";

        private readonly DbTransaction? transaction;

        //OpenSession and BeginTransaction: the session closes the connection, and rolls back a
        //transaction it did not commit. Use: it touches neither.
        private readonly bool owned;

        private bool finished;
        private bool disposed;

        private DatabaseSession(BaseDatabase database, DatabaseContext configuration, DbConnection connection, DbTransaction? transaction, bool owned)
        {
            Database = database;
            Connection = connection;
            this.transaction = transaction;
            this.owned = owned;
            Context = new OperationContext(connection, transaction, configuration.CommandBuilder, configuration.Options, configuration.Logger)
            {
                BeforeOperation = Check,
                OwnsConnection = owned
            };
        }

        /// <summary>A session that owns its connection, and its transaction when it has one.</summary>
        internal static DatabaseSession Owning(BaseDatabase database, DatabaseContext configuration, DbConnection connection, DbTransaction? transaction)
            => new(database, configuration, connection, transaction, owned: true);

        /// <summary>A session over a connection and a transaction another holder owns.</summary>
        internal static DatabaseSession Using(BaseDatabase database, DatabaseContext configuration, DbConnection connection, DbTransaction? transaction)
            => new(database, configuration, connection, transaction, owned: false);

        /// <summary>The database whose configuration the session runs with, and which logs its failures.</summary>
        internal BaseDatabase Database { get; }

        /// <summary>What every operation of the session, and of its table views, runs with.</summary>
        internal OperationContext Context { get; }

        public DbConnection Connection { get; }

        public DbTransaction? Transaction => finished ? null : transaction;

        public IDatabaseTable<T> Table<T>()
        {
            ThrowIfDisposed();
            return new DatabaseTable<T>(this, null);
        }

        public IDatabaseTable<T> Table<T>(string name, string? schema = null)
        {
            ThrowIfDisposed();
            return new DatabaseTable<T>(this, TableName.Create(name, schema));
        }

        public async Task<List<T>> Query<T>(string sql, object? param = null, CancellationToken cancellationToken = default)
        {
            try
            {
                var sw = Stopwatch.StartNew();
                var list = await TableOperations.ReadRows<T>(Context, sql, param, null, cancellationToken);
                Context.Trace($"Query<{typeof(T).Name}>({param}) -> {list.Count} [{sw.ElapsedMilliseconds}ms]");
                return list;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                Log(ex, $"Query<{typeof(T).Name}>", sql, param);
                throw;
            }
        }

        public async Task<T?> QuerySingle<T>(string sql, object? param = null, CancellationToken cancellationToken = default)
        {
            try
            {
                return await TableOperations.ReadRow<T>(Context, sql, param, cancellationToken);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                Log(ex, $"QuerySingle<{typeof(T).Name}>", sql, param);
                throw;
            }
        }

        public IAsyncEnumerable<T> QueryStream<T>(string sql, object? param = null, CancellationToken cancellationToken = default)
            => DatabaseStream.Logged(TableOperations.StreamRows<T>(Context, sql, param, null, cancellationToken), ex => Log(ex, $"QueryStream<{typeof(T).Name}>", sql, param), cancellationToken);

        public async Task<int> Execute(string sql, object? param = null, CancellationToken cancellationToken = default)
        {
            try
            {
                return await TableOperations.Execute(Context, sql, param, cancellationToken);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                Log(ex, nameof(Execute), sql, param);
                throw;
            }
        }

        public SqlStatement Sql(ref SqlInterpolatedStringHandler sql)
        {
            ThrowIfDisposed();
            return SqlStatement.Of(ref sql, this);
        }

        async Task<TResult> ISqlTarget.Run<TResult>(SqlStatement statement, string operation, Func<OperationContext, RenderedSql, Task<TResult>> work, CancellationToken cancellationToken)
        {
            RenderedSql? rendered = null;
            try
            {
                rendered = statement.Render(Context.CommandBuilder);
                return await work(Context, rendered);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                Database.LogFailure(ex, $"Database.Session.Sql.{operation}", RenderedSql.Details(rendered));
                throw;
            }
        }

        //Nothing runs until the first row is requested, rendering included, as from a database: a
        //failure to render is raised there, and logged as any failure of the stream.
        IAsyncEnumerable<T> ISqlTarget.Stream<T>(SqlStatement statement, string operation, Func<OperationContext, RenderedSql, IAsyncEnumerable<T>> rows, CancellationToken cancellationToken)
        {
            RenderedSql? rendered = null;
            return DatabaseStream.Logged(Rendered(), ex => Database.LogFailure(ex, $"Database.Session.Sql.{operation}", RenderedSql.Details(rendered)), cancellationToken);

            async IAsyncEnumerable<T> Rendered()
            {
                rendered = statement.Render(Context.CommandBuilder);
                await foreach (var row in rows(Context, rendered))
                    yield return row;
            }
        }

        public Task Commit(CancellationToken cancellationToken = default)
            => End(nameof(Commit), t => t.CommitAsync(cancellationToken), cancellationToken);

        public Task Rollback(CancellationToken cancellationToken = default)
            => End(nameof(Rollback), t => t.RollbackAsync(cancellationToken), cancellationToken);

        /// <summary>
        ///     Marks the session disposed; a second call does nothing. A session that owns its
        ///     connection rolls back a transaction it did not commit (a failure is logged, not thrown),
        ///     then closes the connection. A session from <c>Use</c> touches neither. While a bulk
        ///     insert writes on the connection it owns, the call is logged and does nothing.
        /// </summary>
        public async ValueTask DisposeAsync()
        {
            if (disposed)
                return;

            //A disposal neither throws nor sends anything on a connection a bulk insert is writing on:
            //the session stays as it is, for the disposal that follows the bulk insert.
            if (owned && BulkWriteGuard.IsWriting(Connection))
            {
                Database.LogFailure(BulkWriteGuard.Refused(), "Database.Session.Dispose", "\n\twhile disposing the session");
                return;
            }

            disposed = true;

            if (!owned)
                return;

            try
            {
                if (transaction is not null)
                {
                    //Nothing to roll back once the transaction has ended behind the session's back
                    //(a deadlock victim, an error that aborts it, a library that committed it): the
                    //rollback would only throw, and be logged as a failure.
                    if (!finished && !HasEnded(transaction, out _))
                        await Quietly("Database.Session.Rollback", () => transaction.RollbackAsync());
                    await Quietly("Database.Session.DisposeTransaction", () => transaction.DisposeAsync().AsTask());
                }
            }
            finally
            {
                await Connection.DisposeAsync();
            }
        }

        /// <summary>
        ///     The check that runs before each operation, in place of opening the connection: the
        ///     session is not disposed, its transaction is not finished, its connection is open, and a
        ///     transaction it holds is still attached to that connection. It never opens anything.
        /// </summary>
        internal Task Check(CancellationToken cancellationToken)
        {
            ThrowIfDisposed();

            if (finished)
                throw new InvalidOperationException(FinishedMessage);

            if (Connection.State != ConnectionState.Open)
                throw new DatabaseException($"The connection of this session is {Connection.State}, not open: it was closed outside the session, which never reopens it.");

            if (transaction is not null)
                CheckNotEnded(transaction);

            return Task.CompletedTask;
        }

        //Named after the public interface: the class is internal.
        internal void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(disposed, typeof(IDatabaseSession));

        //How a provider shows that a transaction has ended: SQL Server and MySQL clear its Connection.
        //Npgsql keeps the Connection after a commit or a rollback, and its IsolationLevel throws
        //InvalidOperationException on a completed transaction; once the transaction is disposed, its
        //Connection throws ObjectDisposedException (an InvalidOperationException). That refusal is
        //wrapped. Without it a transaction another holder ended would go unseen here, and the
        //command would be left to the driver.
        //
        //This is Npgsql behaviour the check depends on, and tests pin it on every provider:
        //A_transaction_committed_behind_a_use_session_gives_a_DatabaseException,
        //A_transaction_rolled_back_behind_a_use_session_gives_a_DatabaseException_and_writes_nothing
        //and A_transaction_disposed_behind_a_use_session_gives_a_DatabaseException (shared suite). A
        //driver upgrade that changes it fails one of them instead of silently running in autocommit.
        private static void CheckNotEnded(DbTransaction transaction)
        {
            if (HasEnded(transaction, out var cause))
                throw cause is null ? new DatabaseException(EndedMessage) : new DatabaseException(EndedMessage, cause);
        }

        //cause: the provider's own exception, when it is what shows the end.
        private static bool HasEnded(DbTransaction transaction, out InvalidOperationException? cause)
        {
            cause = null;
            try
            {
                if (transaction.Connection is null)
                    return true;
                _ = transaction.IsolationLevel;
                return false;
            }
            catch (InvalidOperationException ex)
            {
                cause = ex;
                return true;
            }
        }

        private async Task End(string operation, Func<DbTransaction, Task> end, CancellationToken cancellationToken)
        {
            ThrowIfDisposed();

            if (!owned)
                throw new InvalidOperationException($"A session from {nameof(IDatabase.Use)} never commits or rolls back the transaction it was given: {operation} it where it was begun.");
            if (transaction is null)
                throw new InvalidOperationException($"This session has no transaction, so nothing to {operation}: {operation} is for a session from {nameof(IDatabase)}.{nameof(IDatabase.BeginTransaction)}.");
            if (finished)
                throw new InvalidOperationException(FinishedMessage);
            BulkWriteGuard.ThrowIfWriting(Connection);

            try
            {
                await end(transaction);
                finished = true;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                Database.LogFailure(ex, $"Database.Session.{operation}", string.Empty);
                throw;
            }
        }

        //Disposing a session must not throw: a failure is logged, and the connection still closed.
        private async Task Quietly(string operation, Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (Exception ex)
            {
                Database.LogFailure(ex, operation, "\n\twhile disposing the session");
            }
        }

        private void Log(Exception ex, string operation, string sql, object? param)
            => Database.LogFailure(ex, $"Database.Session.{operation}", $"\n\tsql={sql}\n\tparameters={param}");
    }
}
