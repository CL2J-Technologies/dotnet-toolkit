using System.Data;
using System.Data.Common;
using System.Diagnostics;
using cl2j.Database.CommandBuilders;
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
            => new(connection, null, context.CommandBuilder, context.Options, context.Logger);

        /// <summary>
        ///     A new connection to the database, open, which the caller disposes: the provider's part
        ///     of every operation and session.
        /// </summary>
        protected abstract Task<DbConnection> CreateConnection();

        //For the table views of this database.
        internal Task<DbConnection> OpenConnection() => CreateConnection();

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

        public async Task<string> BuildSelectStatement<T>(string? sqlStatement = null)
        {
            using var connection = await CreateConnection();
            return ConnectionExtensions.BuildSelectStatement<T>(context.CommandBuilder, sqlStatement);
        }

        public async Task<List<T>> Query<T>()
        {
            try
            {
                using var connection = await CreateConnection();
                return await ConnectionExtensions.Query<T>(ContextOf(connection), null, CancellationToken.None);
            }
            catch (Exception ex)
            {
                if (logger.IsEnabled(options.ExceptionLevel))
                    logger.Log(options.ExceptionLevel, ex, $"Database.Get<{typeof(T).Name}> - Exception thrown\n\tException={ex.Message}");
                throw;
            }
        }

        public async Task<List<T>> Query<T>(string sql, object? param = null)
        {
            try
            {
                var sw = Stopwatch.StartNew();
                using var connection = await CreateConnection();
                var list = await ConnectionExtensions.ReadRows<T>(ContextOf(connection), sql, param, false, CancellationToken.None);
                if (logger.IsEnabled(options.TraceLevel))
                    logger.Log(options.TraceLevel, $"GetAll<{typeof(T).Name}>({param}) -> {list.Count} [{sw.ElapsedMilliseconds}ms]");

                return list;
            }
            catch (Exception ex)
            {
                if (logger.IsEnabled(options.ExceptionLevel))
                    logger.Log(options.ExceptionLevel, ex, $"Database.GetAll<{typeof(T).Name}> - Exception thrown\n\tsql={sql}\n\tparameters={param}\n\tException={ex.Message}");
                throw;
            }
        }

        public async Task<List<T>> Query<T>(object? param)
        {
            try
            {
                using var connection = await CreateConnection();
                return await ConnectionExtensions.Query<T>(ContextOf(connection), param, CancellationToken.None);
            }
            catch (Exception ex)
            {
                if (logger.IsEnabled(options.ExceptionLevel))
                    logger.Log(options.ExceptionLevel, ex, $"Database.Get<{typeof(T).Name}> - Exception thrown\n\tparameters={param}\n\tException={ex.Message}");
                throw;
            }
        }

        public IAsyncEnumerable<T> QueryStream<T>(CancellationToken cancellationToken = default)
            => Stream(connection => ConnectionExtensions.QueryStream<T>(ContextOf(connection), null, cancellationToken), $"Database.QueryStream<{typeof(T).Name}>", string.Empty, cancellationToken);

        public IAsyncEnumerable<T> QueryStream<T>(string sql, object? param = null, CancellationToken cancellationToken = default)
            => Stream(connection => ConnectionExtensions.StreamRows<T>(ContextOf(connection), sql, param, false, cancellationToken), $"Database.QueryStream<{typeof(T).Name}>", $"\n\tsql={sql}\n\tparameters={param}", cancellationToken);

        public IAsyncEnumerable<T> QueryStream<T>(object? param, CancellationToken cancellationToken = default)
            => Stream(connection => ConnectionExtensions.QueryStream<T>(ContextOf(connection), param, cancellationToken), $"Database.QueryStream<{typeof(T).Name}>", $"\n\tparameters={param}", cancellationToken);

        private IAsyncEnumerable<T> Stream<T>(Func<DbConnection, IAsyncEnumerable<T>> query, string operation, string details, CancellationToken cancellationToken)
            => DatabaseStream.Over(CreateConnection, query, ex => LogFailure(ex, operation, details), cancellationToken);

        internal void LogFailure(Exception ex, string operation, string details)
        {
            if (logger.IsEnabled(options.ExceptionLevel))
                logger.Log(options.ExceptionLevel, ex, $"{operation} - Exception thrown{details}\n\tException={ex.Message}");
        }

        public async Task<T?> QuerySingle<T>(string sql, object? param = null)
        {
            try
            {
                using var connection = await CreateConnection();
                return await ConnectionExtensions.ReadRow<T>(ContextOf(connection), sql, param, CancellationToken.None);
            }
            catch (Exception ex)
            {
                if (logger.IsEnabled(options.ExceptionLevel))
                    logger.Log(options.ExceptionLevel, ex, $"Database.Get<{typeof(T).Name}> - Exception thrown\n\tsql={sql}\n\tparameters={param}\n\tException={ex.Message}");
                throw;
            }
        }

        public async Task<T?> QuerySingle<T>(object param)
        {
            try
            {
                using var connection = await CreateConnection();
                return await ConnectionExtensions.QuerySingle<T>(ContextOf(connection), null, param, CancellationToken.None);
            }
            catch (Exception ex)
            {
                if (logger.IsEnabled(options.ExceptionLevel))
                    logger.Log(options.ExceptionLevel, ex, $"Database.Get<{typeof(T).Name}> - Exception thrown\n\tparameters={param}\n\tException={ex.Message}");
                throw;
            }
        }

        public async Task<List<T>> QueryKeys<T>(IEnumerable<string> keys)
        {
            try
            {
                using var connection = await CreateConnection();
                return await ConnectionExtensions.QueryKeys<T>(ContextOf(connection), null, keys, CancellationToken.None);
            }
            catch (Exception ex)
            {
                if (logger.IsEnabled(options.ExceptionLevel))
                    logger.Log(options.ExceptionLevel, ex, $"Database.QueryKeys<{typeof(T).Name}> - Exception thrown\n\tException={ex.Message}");
                throw;
            }
        }

        public async Task<bool> Exists<T>(object param)
        {
            var t = await QuerySingle<T>(param);
            return t is not null;
        }


        public async Task<string> NewKey<T>()
        {
            try
            {
                using var connection = await CreateConnection();
                return await ConnectionExtensions.NewKey<T>(ContextOf(connection), CancellationToken.None);
            }
            catch (Exception ex)
            {
                if (logger.IsEnabled(options.ExceptionLevel))
                    logger.Log(options.ExceptionLevel, ex, $"Database.NewKey<{typeof(T).Name}> - Exception thrown");
                throw;
            }
        }


        public async Task<T> Insert<T>(T t) where T : class
        {
            try
            {
                using var connection = await CreateConnection();
                await ConnectionExtensions.Insert(ContextOf(connection), null, t, CancellationToken.None);
                return t;
            }
            catch (Exception ex)
            {
                if (logger.IsEnabled(options.ExceptionLevel))
                    logger.Log(options.ExceptionLevel, ex, $"Database.Insert<{typeof(T).Name}> - Exception thrown");
                throw;
            }
        }

        public async Task<T> Update<T>(T t) where T : class
        {
            try
            {
                using var connection = await CreateConnection();
                await ConnectionExtensions.Update(ContextOf(connection), null, t, CancellationToken.None);
                return t;
            }
            catch (Exception ex)
            {
                if (logger.IsEnabled(options.ExceptionLevel))
                    logger.Log(options.ExceptionLevel, ex, $"Database.Update<{typeof(T).Name}> - Exception thrown");
                throw;
            }
        }

        public async Task Update<T, TValue>(T t, string columnName, TValue value) where T : class
        {
            try
            {
                using var connection = await CreateConnection();
                await ConnectionExtensions.UpdateColumn(ContextOf(connection), null, t, columnName, value, CancellationToken.None);
            }
            catch (Exception ex)
            {
                if (logger.IsEnabled(options.ExceptionLevel))
                    logger.Log(options.ExceptionLevel, ex, $"Database.Update<{typeof(T).Name}> - Exception thrown");
                throw;
            }
        }

        public async Task DeleteKey<T>(object key) where T : class
        {
            try
            {
                using var connection = await CreateConnection();
                await ConnectionExtensions.DeleteKey<T>(ContextOf(connection), null, key, CancellationToken.None);
            }
            catch (Exception ex)
            {
                if (logger.IsEnabled(options.ExceptionLevel))
                    logger.Log(options.ExceptionLevel, ex, $"Database.DeleteKey<{typeof(T).Name}> - Exception thrown");
                throw;
            }
        }

        public async Task<int> Execute(string sql, object? param = null)
        {
            try
            {
                using var connection = await CreateConnection();
                return await ConnectionExtensions.Execute(ContextOf(connection), sql, param, CancellationToken.None);
            }
            catch (Exception ex)
            {
                if (logger.IsEnabled(options.ExceptionLevel))
                    logger.Log(options.ExceptionLevel, ex, $"Database.Execute - Exception thrown\n\tsql={sql}\n\tparameters={param}\n\tException={ex.Message}");
                throw;
            }
        }
    }
}
