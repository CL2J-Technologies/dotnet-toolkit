using System.Data;
using System.Diagnostics;
using Dapper;
using Dapper.Contrib.Extensions;
using Microsoft.Extensions.Logging;

namespace cl2j.DataStore.Database
{
    [Obsolete("cl2j.DataStore.Database is deprecated. Use cl2j.Database, which maps by attribute rather than by Dapper.Contrib convention. It is not a drop-in: entities declare their columns with [Column] and their key with [Column(IsKey = true)], and queries go through IDatabase and its sessions instead of a repository base class.")]
    public abstract class DatabaseRepository(ILogger logger)
    {
        protected readonly ILogger logger = logger;

        protected abstract Task<IDbConnection> CreateConnection();

        public async Task<List<T>> GetAll<T>(string sql, object? param = null)
        {
            try
            {
                var sw = Stopwatch.StartNew();
                using var connection = await CreateConnection();
                var list = (await connection.QueryAsync<T>(sql, param)).ToList();
                if (logger.IsEnabled(LogLevel.Trace))
                    logger.LogTrace($"GetAll<{typeof(T).Name}>({param}) -> {list.Count} [{sw.ElapsedMilliseconds}ms]");

                return list;
            }
            catch (Exception ex)
            {
                if (logger.IsEnabled(LogLevel.Debug))
                    logger.LogDebug(ex, $"DatabaseRepository.GetAll<{typeof(T).Name}> - Exception thrown\n\tsql={sql}\n\tparameters={param}\n\tException={ex.Message}");
                throw;
            }
        }

        public async Task<T?> Get<T>(string sql, object? param = null)
        {
            try
            {
                using var connection = await CreateConnection();
                var t = await connection.QueryFirstOrDefaultAsync<T>(sql, param);
                return t;
            }
            catch (Exception ex)
            {
                if (logger.IsEnabled(LogLevel.Debug))
                    logger.LogDebug(ex, $"DatabaseRepository.Get<{typeof(T).Name}> - Exception thrown\n\tsql={sql}\n\tparameters={param}\n\tException={ex.Message}");
                throw;
            }
        }

        public async Task Insert<T>(T t) where T : class
        {
            try
            {
                using var connection = await CreateConnection();
                await connection.InsertAsync(t);
            }
            catch (Exception ex)
            {
                if (logger.IsEnabled(LogLevel.Debug))
                    logger.LogDebug(ex, $"DatabaseRepository.Insert<{typeof(T).Name}> - Exception thrown");
                throw;
            }
        }

        public async Task Update<T>(T t) where T : class
        {
            try
            {
                using var connection = await CreateConnection();
                await connection.UpdateAsync(t);
            }
            catch (Exception ex)
            {
                if (logger.IsEnabled(LogLevel.Debug))
                    logger.LogDebug(ex, $"DatabaseRepository.Update<{typeof(T).Name}> - Exception thrown");
                throw;
            }
        }

        public async Task<int> Execute(string sql, object? param = null)
        {
            try
            {
                using var connection = await CreateConnection();
                return await connection.ExecuteAsync(sql, param);
            }
            catch (Exception ex)
            {
                if (logger.IsEnabled(LogLevel.Debug))
                    logger.LogDebug(ex, $"DatabaseRepository.Execute - Exception thrown\n\tsql={sql}\n\tparameters={param}\n\tException={ex.Message}");
                throw;
            }
        }
    }
}
