using System.Data;
using System.Data.Common;
using System.Diagnostics;
using cl2j.Database.CommandBuilders;
using Microsoft.Extensions.Logging;

namespace cl2j.Database.Databases
{
    public abstract class BaseDatabase(DatabaseOptions options, ILogger logger) : IDatabase, ISqlTarget
    {
        protected readonly ILogger logger = logger;

        private readonly DatabaseContext? context;

        /// <summary>
        ///     A database that carries its own command builder, options and logger, which is how the
        ///     dependency injection registrations build it. The connections it opens carry them
        ///     too (see <see cref="Attach"/>), so the <c>DbConnection</c> extensions called on them
        ///     use this database's configuration rather than the process-wide static one.
        /// </summary>
        protected BaseDatabase(ICommandBuilder commandBuilder, DatabaseOptions options, ILogger logger)
            : this(options, logger)
        {
            ArgumentNullException.ThrowIfNull(commandBuilder);
            context = new DatabaseContext(commandBuilder, options, logger);
        }

        /// <summary>
        ///     Ties this database's command builder, options and logger to a connection it has just
        ///     created. A provider's <see cref="CreateConnection"/> calls it on the connection it
        ///     returns. Does nothing for a database built without a command builder, whose
        ///     connections keep using the static configuration.
        /// </summary>
        protected DbConnection Attach(DbConnection connection)
        {
            if (context is not null)
                DatabaseConnectionContext.Attach(connection, context);

            return connection;
        }

        /// <summary>
        ///     The command builder this database carries, the one its connections use; <c>null</c>
        ///     for a database built without one.
        /// </summary>
        internal ICommandBuilder? CommandBuilder => context?.CommandBuilder;

        /// <summary>
        ///     What an operation runs with on a connection this database opened: its own command
        ///     builder, options and logger, never ones looked up from the connection. <c>null</c> for a
        ///     database built without a command builder, whose operations go through the
        ///     <c>DbConnection</c> extensions, as they always did.
        /// </summary>
        internal OperationContext? ContextOf(DbConnection connection)
            => context is null ? null : new OperationContext(connection, null, context.CommandBuilder, context.Options, context.Logger);

        public abstract Task<DbConnection> CreateConnection();

        /// <inheritdoc/>
        /// <exception cref="InvalidOperationException">This database was built without a command builder.</exception>
        public Task<IDatabaseSession> OpenSession(CancellationToken cancellationToken = default)
            => StartSession(null, nameof(OpenSession), cancellationToken);

        /// <inheritdoc/>
        /// <exception cref="InvalidOperationException">This database was built without a command builder.</exception>
        public Task<IDatabaseSession> BeginTransaction(IsolationLevel isolationLevel = IsolationLevel.Unspecified, CancellationToken cancellationToken = default)
            => StartSession(isolationLevel, nameof(BeginTransaction), cancellationToken);

        /// <inheritdoc/>
        /// <exception cref="InvalidOperationException">This database was built without a command builder.</exception>
        public IDatabaseSession Use(DbConnection connection, DbTransaction? transaction = null)
        {
            ArgumentNullException.ThrowIfNull(connection);

            var configuration = OwnConfiguration(nameof(Use));
            if (!configuration.CommandBuilder.Support(connection))
                throw new ArgumentException($"The command builder of this database, '{configuration.CommandBuilder.GetType().Name}', does not support a '{connection.GetType().Name}'.", nameof(connection));
            if (transaction is not null)
                RequireTransactionOf(connection, transaction);

            return DatabaseSession.Using(this, configuration, connection, transaction);
        }

        /// <inheritdoc/>
        /// <remarks>
        ///     An operation of the statement on a database built without a command builder fails with
        ///     <see cref="InvalidOperationException"/>, which is logged: the statement is never rendered
        ///     with a command builder looked up from the connection.
        /// </remarks>
        public SqlStatement Sql(ref SqlInterpolatedStringHandler sql) => SqlStatement.Of(ref sql, this);

        async Task<TResult> ISqlTarget.Run<TResult>(SqlStatement statement, string operation, Func<OperationContext, RenderedSql, Task<TResult>> work, CancellationToken cancellationToken)
        {
            RenderedSql? rendered = null;
            try
            {
                var configuration = OwnConfiguration(nameof(Sql));
                rendered = statement.Render(configuration.CommandBuilder);
                using var connection = await CreateConnection();
                return await work(new OperationContext(connection, null, configuration.CommandBuilder, configuration.Options, configuration.Logger), rendered);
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
            DatabaseContext? configuration = null;
            RenderedSql? rendered = null;
            return DatabaseStream.Over(
                () =>
                {
                    configuration = OwnConfiguration(nameof(Sql));
                    rendered = statement.Render(configuration.CommandBuilder);
                    return CreateConnection();
                },
                connection => rows(new OperationContext(connection, null, configuration!.CommandBuilder, configuration.Options, configuration.Logger), rendered!),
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
                var configuration = OwnConfiguration(operation);
                connection = await CreateConnection();

                //Once, as the session starts: a provider's CreateConnection hands it over open. The
                //session never opens it again.
                if (connection.State != ConnectionState.Open)
                    await connection.OpenAsync(cancellationToken);

                var transaction = isolationLevel is { } level ? await connection.BeginTransactionAsync(level, cancellationToken) : null;
                return DatabaseSession.Owning(this, configuration, connection, transaction);
            }
            catch (Exception ex)
            {
                connection?.Dispose();
                if (!cancellationToken.IsCancellationRequested)
                    LogFailure(ex, $"Database.{operation}", string.Empty);
                throw;
            }
        }

        //A session and a Sql(...) statement take their command builder, options and logger from their
        //database, never from the connection, so a database built without them has none to give.
        private DatabaseContext OwnConfiguration(string operation)
            => context ?? throw new InvalidOperationException($"'{GetType().Name}' was built without a command builder, which {operation} needs: it never looks one up from the connection. Build the database with its command builder, as the dependency injection registrations do.");

        public async Task<string> BuildSelectStatement<T>(string? sqlStatement = null)
        {
            using var connection = await CreateConnection();
            return CommandBuilder is { } commandBuilder
                ? ConnectionExtensions.BuildSelectStatement<T>(commandBuilder, sqlStatement)
                : connection.BuildSelectStatement<T>(sqlStatement);
        }

        public async Task<List<T>> Query<T>()
        {
            try
            {
                using var connection = await CreateConnection();
                var result = ContextOf(connection) is { } own
                    ? await ConnectionExtensions.Query<T>(own, null, CancellationToken.None)
                    : await connection.Query<T>();
                return result;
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
                var list = (ContextOf(connection) is { } own
                    ? await ConnectionExtensions.ReadRows<T>(own, sql, param, false, CancellationToken.None)
                    : await connection.Query<T>(sql, param)).ToList();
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
                var result = ContextOf(connection) is { } own
                    ? await ConnectionExtensions.Query<T>(own, param, CancellationToken.None)
                    : await connection.Query<T>(param);
                return result;
            }
            catch (Exception ex)
            {
                if (logger.IsEnabled(options.ExceptionLevel))
                    logger.Log(options.ExceptionLevel, ex, $"Database.Get<{typeof(T).Name}> - Exception thrown\n\tparameters={param}\n\tException={ex.Message}");
                throw;
            }
        }

        public IAsyncEnumerable<T> QueryStream<T>(CancellationToken cancellationToken = default)
            => Stream(connection => ContextOf(connection) is { } own
                ? ConnectionExtensions.QueryStream<T>(own, null, cancellationToken)
                : connection.QueryStream<T>((object?)null, cancellationToken), $"Database.QueryStream<{typeof(T).Name}>", string.Empty, cancellationToken);

        public IAsyncEnumerable<T> QueryStream<T>(string sql, object? param = null, CancellationToken cancellationToken = default)
            => Stream(connection => ContextOf(connection) is { } own
                ? ConnectionExtensions.StreamRows<T>(own, sql, param, false, cancellationToken)
                : connection.QueryStream<T>(sql, param, cancellationToken), $"Database.QueryStream<{typeof(T).Name}>", $"\n\tsql={sql}\n\tparameters={param}", cancellationToken);

        public IAsyncEnumerable<T> QueryStream<T>(object? param, CancellationToken cancellationToken = default)
            => Stream(connection => ContextOf(connection) is { } own
                ? ConnectionExtensions.QueryStream<T>(own, param, cancellationToken)
                : connection.QueryStream<T>(param, cancellationToken), $"Database.QueryStream<{typeof(T).Name}>", $"\n\tparameters={param}", cancellationToken);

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
                var t = ContextOf(connection) is { } own
                    ? await ConnectionExtensions.ReadRow<T>(own, sql, param, CancellationToken.None)
                    : await connection.QuerySingle<T>(sql, param);
                return t;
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
                var t = ContextOf(connection) is { } own
                    ? await ConnectionExtensions.QuerySingle<T>(own, null, param, CancellationToken.None)
                    : await connection.QuerySingle<T>(param);
                return t;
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
                var result = ContextOf(connection) is { } own
                    ? await ConnectionExtensions.QueryKeys<T>(own, null, keys, CancellationToken.None)
                    : await connection.QueryKeys<T>(keys);
                return result;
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
                return ContextOf(connection) is { } own
                    ? await ConnectionExtensions.NewKey<T>(own, CancellationToken.None)
                    : await connection.NewKey<T>();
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
                if (ContextOf(connection) is { } own)
                    await ConnectionExtensions.Insert(own, null, t, CancellationToken.None);
                else
                    await connection.Insert(t);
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
                if (ContextOf(connection) is { } own)
                    await ConnectionExtensions.Update(own, null, t, CancellationToken.None);
                else
                    await connection.Update(t);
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
                if (ContextOf(connection) is { } own)
                    await ConnectionExtensions.UpdateColumn(own, null, t, columnName, value, CancellationToken.None);
                else
                    await connection.UpdateColumn(t, columnName, value);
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
                if (ContextOf(connection) is { } own)
                    await ConnectionExtensions.DeleteKey<T>(own, null, key, CancellationToken.None);
                else
                    await connection.DeleteKey<T>(key);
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
                return ContextOf(connection) is { } own
                    ? await ConnectionExtensions.Execute(own, sql, param, CancellationToken.None)
                    : await connection.Execute(sql, param);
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
