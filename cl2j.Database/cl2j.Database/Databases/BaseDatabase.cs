using System.Data;
using System.Data.Common;
using System.Diagnostics;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Descriptors;
using Microsoft.Extensions.Logging;

namespace cl2j.Database.Databases
{
    public abstract class BaseDatabase : IDatabase, ISqlTarget
    {
        protected readonly ILogger logger;

        private readonly DatabaseOptions options;
        private readonly DatabaseContext context;

        /// <summary>
        ///     A database with its own command builder, options and logger, which its operations, its
        ///     table views and its sessions run with. The dependency injection registrations build it
        ///     this way.
        /// </summary>
        protected BaseDatabase(ICommandBuilder commandBuilder, DatabaseOptions options, ILogger logger)
        {
            ArgumentNullException.ThrowIfNull(commandBuilder);
            this.options = options;
            this.logger = logger;
            context = new DatabaseContext(commandBuilder, options, logger);
        }

        /// <summary>The command builder of this database.</summary>
        internal ICommandBuilder CommandBuilder => context.CommandBuilder;

        /// <summary>
        ///     What an operation runs with on a connection this database opened: its own command
        ///     builder, options and logger, never ones looked up from the connection.
        /// </summary>
        internal OperationContext ContextOf(DbConnection connection)
            => new(connection, null, context.CommandBuilder, context.Options, context.Logger) { OpenedForThisCall = true, OwnsConnection = true };

        /// <summary>
        ///     A new connection to the database, open, which the caller disposes: the provider's part
        ///     of every operation and session.
        /// </summary>
        protected abstract Task<DbConnection> CreateConnection();

        //For the table views of this database.
        internal Task<DbConnection> OpenConnection() => CreateConnection();

        /// <inheritdoc/>
        public IDatabaseTable<T> Table<T>() => new DatabaseTable<T>(this, null);

        /// <inheritdoc/>
        public IDatabaseTable<T> Table<T>(string name, string? schema = null) => new DatabaseTable<T>(this, TableName.Create(name, schema));

        /// <inheritdoc/>
        public Task<IDatabaseSession> OpenSession(CancellationToken cancellationToken = default)
            => StartSession(null, nameof(OpenSession), cancellationToken);

        /// <inheritdoc/>
        public Task<IDatabaseSession> BeginTransaction(IsolationLevel isolationLevel = IsolationLevel.Unspecified, CancellationToken cancellationToken = default)
            => StartSession(isolationLevel, nameof(BeginTransaction), cancellationToken);

        /// <inheritdoc/>
        public IDatabaseSession Use(DbConnection connection, DbTransaction? transaction = null)
        {
            ArgumentNullException.ThrowIfNull(connection);

            if (!context.CommandBuilder.Support(connection))
                throw new ArgumentException($"The command builder of this database, '{context.CommandBuilder.GetType().Name}', does not support a '{connection.GetType().Name}'.", nameof(connection));
            if (transaction is not null)
                RequireTransactionOf(connection, transaction);

            return DatabaseSession.Using(this, context, connection, transaction);
        }

        /// <inheritdoc/>
        public SqlStatement Sql(ref SqlInterpolatedStringHandler sql) => SqlStatement.Of(ref sql, this);

        async Task<TResult> ISqlTarget.Run<TResult>(SqlStatement statement, string operation, Func<OperationContext, RenderedSql, Task<TResult>> work, CancellationToken cancellationToken)
        {
            RenderedSql? rendered = null;
            try
            {
                rendered = statement.Render(context.CommandBuilder);
                using var connection = await CreateConnection();
                return await work(ContextOf(connection), rendered);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                LogFailure(ex, $"Database.Sql.{operation}", RenderedSql.Details(rendered));
                throw;
            }
        }

        IAsyncEnumerable<T> ISqlTarget.Stream<T>(SqlStatement statement, string operation, Func<OperationContext, RenderedSql, IAsyncEnumerable<T>> rows, CancellationToken cancellationToken)
        {
            //Set when the enumeration starts, by the first step of the stream, whose failure is logged.
            RenderedSql? rendered = null;
            return DatabaseStream.Over(
                () =>
                {
                    rendered = statement.Render(context.CommandBuilder);
                    return CreateConnection();
                },
                connection => rows(ContextOf(connection), rendered!),
                ex => LogFailure(ex, $"Database.Sql.{operation}", RenderedSql.Details(rendered)),
                cancellationToken);
        }

        //A provider whose transaction has been disposed may refuse to name its connection.
        private static void RequireTransactionOf(DbConnection connection, DbTransaction transaction)
        {
            const string Message = "The transaction is not one of this connection, or it has already ended.";
            DbConnection? owner;
            try
            {
                owner = transaction.Connection;
            }
            catch (InvalidOperationException ex)
            {
                throw new ArgumentException(Message, nameof(transaction), ex);
            }

            if (!ReferenceEquals(owner, connection))
                throw new ArgumentException(Message, nameof(transaction));
        }

        private async Task<IDatabaseSession> StartSession(IsolationLevel? isolationLevel, string operation, CancellationToken cancellationToken)
        {
            //Before any connection is made: a token already cancelled gets no live session.
            cancellationToken.ThrowIfCancellationRequested();

            DbConnection? connection = null;
            try
            {
                connection = await CreateConnection();

                //Once, as the session starts: a provider's CreateConnection hands it over open. The
                //session never opens it again.
                if (connection.State != ConnectionState.Open)
                    await connection.OpenAsync(cancellationToken);

                var transaction = isolationLevel is { } level ? await connection.BeginTransactionAsync(level, cancellationToken) : null;
                return DatabaseSession.Owning(this, context, connection, transaction);
            }
            catch (Exception ex)
            {
                connection?.Dispose();
                if (!cancellationToken.IsCancellationRequested)
                    LogFailure(ex, $"Database.{operation}", string.Empty);
                throw;
            }
        }

        public async Task<List<T>> Query<T>(string sql, object? param = null, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(sql);
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                var sw = Stopwatch.StartNew();
                using var connection = await CreateConnection();
                var list = await TableOperations.ReadRows<T>(ContextOf(connection), sql, param, null, cancellationToken);
                if (logger.IsEnabled(options.TraceLevel))
                    logger.Log(options.TraceLevel, $"Query<{typeof(T).Name}>({param}) -> {list.Count} [{sw.ElapsedMilliseconds}ms]");

                return list;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                if (logger.IsEnabled(options.ExceptionLevel))
                    logger.Log(options.ExceptionLevel, ex, $"Database.Query<{typeof(T).Name}> - Exception thrown\n\tsql={sql}\n\tparameters={param}\n\tException={ex.Message}");
                throw;
            }
        }

        public IAsyncEnumerable<T> QueryStream<T>(string sql, object? param = null, CancellationToken cancellationToken = default)
            => DatabaseStream.Over(
                () =>
                {
                    //Checked when the enumeration starts, not when the stream is made, and before a
                    //connection is.
                    ArgumentNullException.ThrowIfNull(sql);
                    return CreateConnection();
                },
                connection => TableOperations.StreamRows<T>(ContextOf(connection), sql, param, null, cancellationToken),
                ex => LogFailure(ex, $"Database.QueryStream<{typeof(T).Name}>", $"\n\tsql={sql}\n\tparameters={param}"),
                cancellationToken);

        internal void LogFailure(Exception ex, string operation, string details)
        {
            if (logger.IsEnabled(options.ExceptionLevel))
                logger.Log(options.ExceptionLevel, ex, $"{operation} - Exception thrown{details}\n\tException={ex.Message}");
        }

        public async Task<T?> QuerySingle<T>(string sql, object? param = null, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(sql);
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                using var connection = await CreateConnection();
                return await TableOperations.ReadRow<T>(ContextOf(connection), sql, param, cancellationToken);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                if (logger.IsEnabled(options.ExceptionLevel))
                    logger.Log(options.ExceptionLevel, ex, $"Database.QuerySingle<{typeof(T).Name}> - Exception thrown\n\tsql={sql}\n\tparameters={param}\n\tException={ex.Message}");
                throw;
            }
        }

        public async Task<int> Execute(string sql, object? param = null, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(sql);
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                using var connection = await CreateConnection();
                return await TableOperations.Execute(ContextOf(connection), sql, param, cancellationToken);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                if (logger.IsEnabled(options.ExceptionLevel))
                    logger.Log(options.ExceptionLevel, ex, $"Database.Execute - Exception thrown\n\tsql={sql}\n\tparameters={param}\n\tException={ex.Message}");
                throw;
            }
        }
    }
}
