using System.Data.Common;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using cl2j.Database.CommandBuilders;
using Microsoft.Extensions.Logging;

namespace cl2j.Database.Databases
{
    public abstract class BaseDatabase(DatabaseOptions options, ILogger logger) : IDatabase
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

        public abstract Task<DbConnection> CreateConnection();

        public async Task<string> BuildSelectStatement<T>(string? sqlStatement = null)
        {
            using var connection = await CreateConnection();
            return connection.BuildSelectStatement<T>(sqlStatement);
        }

        public async Task<List<T>> Query<T>()
        {
            try
            {
                using var connection = await CreateConnection();
                var result = await connection.Query<T>();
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
                var list = (await connection.Query<T>(sql, param)).ToList();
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
                var result = await connection.Query<T>(param);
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
            => Stream(connection => connection.QueryStream<T>((object?)null, cancellationToken), $"Database.QueryStream<{typeof(T).Name}>", string.Empty, cancellationToken);

        public IAsyncEnumerable<T> QueryStream<T>(string sql, object? param = null, CancellationToken cancellationToken = default)
            => Stream(connection => connection.QueryStream<T>(sql, param, cancellationToken), $"Database.QueryStream<{typeof(T).Name}>", $"\n\tsql={sql}\n\tparameters={param}", cancellationToken);

        public IAsyncEnumerable<T> QueryStream<T>(object? param, CancellationToken cancellationToken = default)
            => Stream(connection => connection.QueryStream<T>(param, cancellationToken), $"Database.QueryStream<{typeof(T).Name}>", $"\n\tparameters={param}", cancellationToken);

        /// <summary>
        ///     Opens a connection, streams <paramref name="query"/> over it, and releases the enumerator
        ///     and the connection when the enumeration ends, whether it ran to the end, was left early,
        ///     failed or was cancelled. A failure is logged and rethrown, as every other operation
        ///     does, except a cancellation the caller asked for, which is not a failure.
        /// </summary>
        private async IAsyncEnumerable<T> Stream<T>(Func<DbConnection, IAsyncEnumerable<T>> query, string operation, string details, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            DbConnection? connection = null;
            IAsyncEnumerator<T>? enumerator = null;
            try
            {
                try
                {
                    connection = await CreateConnection();
                    enumerator = query(connection).GetAsyncEnumerator(cancellationToken);
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    LogStreamFailure(ex, operation, details);
                    throw;
                }

                while (true)
                {
                    try
                    {
                        if (!await enumerator.MoveNextAsync())
                            yield break;
                    }
                    catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                    {
                        LogStreamFailure(ex, operation, details);
                        throw;
                    }

                    yield return enumerator.Current;
                }
            }
            finally
            {
                if (enumerator is not null)
                    await enumerator.DisposeAsync();
                if (connection is not null)
                    await connection.DisposeAsync();
            }
        }

        private void LogStreamFailure(Exception ex, string operation, string details)
        {
            if (logger.IsEnabled(options.ExceptionLevel))
                logger.Log(options.ExceptionLevel, ex, $"{operation} - Exception thrown{details}\n\tException={ex.Message}");
        }

        public async Task<T?> QuerySingle<T>(string sql, object? param = null)
        {
            try
            {
                using var connection = await CreateConnection();
                var t = await connection.QuerySingle<T>(sql, param);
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
                var t = await connection.QuerySingle<T>(param);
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
                var result = await connection.QueryKeys<T>(keys);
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
                return await connection.NewKey<T>();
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
                return await connection.Execute(sql, param);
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
