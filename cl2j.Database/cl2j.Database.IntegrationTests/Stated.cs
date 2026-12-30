using cl2j.Database.Databases;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace cl2j.Database.IntegrationTests.DocumentationSamples
{
    /// <summary>
    ///     What the checks of <c>documentation-statements.txt</c> ask of the server, for the statements of the
    ///     documentation samples.
    /// </summary>
    internal static class Stated
    {
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        /// <summary>
        ///     A column as the pages write it, such as <c>varchar(100) NOT NULL</c>, or <c>none</c> when the
        ///     table has no such column.
        /// </summary>
        public static async Task<string> Column(IDatabase database, string table, string column)
        {
            var found = await Scalar(database, $"""
                SELECT DATA_TYPE
                    + CASE WHEN DATA_TYPE LIKE '%char' THEN '(' + CASE CHARACTER_MAXIMUM_LENGTH WHEN -1 THEN 'max' ELSE CAST(CHARACTER_MAXIMUM_LENGTH AS varchar(10)) END + ')'
                           WHEN DATA_TYPE = 'decimal' THEN '(' + CAST(NUMERIC_PRECISION AS varchar(10)) + ',' + CAST(NUMERIC_SCALE AS varchar(10)) + ')'
                           ELSE '' END
                    + CASE WHEN COLUMNPROPERTY(OBJECT_ID(TABLE_SCHEMA + '.' + TABLE_NAME), COLUMN_NAME, 'IsIdentity') = 1 THEN ' IDENTITY' ELSE '' END
                    + CASE WHEN EXISTS (
                                SELECT 1 FROM sys.indexes i
                                JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
                                JOIN sys.columns sc ON sc.object_id = ic.object_id AND sc.column_id = ic.column_id
                                WHERE i.is_primary_key = 1 AND i.object_id = OBJECT_ID(TABLE_SCHEMA + '.' + TABLE_NAME) AND sc.name = COLUMN_NAME)
                           THEN ' PRIMARY KEY'
                           WHEN IS_NULLABLE = 'YES' THEN ' NULL'
                           ELSE ' NOT NULL' END
                FROM INFORMATION_SCHEMA.COLUMNS
                WHERE TABLE_NAME = '{table}' AND COLUMN_NAME = '{column}'
                """);

            return found ?? "none";
        }

        /// <summary>The first column of the first row, as text.</summary>
        public static async Task<string?> Scalar(IDatabase database, string sql)
        {
            await using var session = await database.OpenSession(Token);
            await using var command = session.Connection.CreateCommand();
            command.CommandText = sql;
            var value = await command.ExecuteScalarAsync(Token);

            return value is null or DBNull ? null : value.ToString();
        }

        /// <summary>The plan of the statement of this database run last whose text holds <paramref name="fragment" />.</summary>
        public static async Task<string> LastPlan(IDatabase database, string fragment)
        {
            var plan = await Scalar(database, $"""
                SELECT TOP 1 CAST(p.query_plan AS nvarchar(max))
                FROM sys.dm_exec_query_stats s
                CROSS APPLY sys.dm_exec_sql_text(s.sql_handle) t
                CROSS APPLY sys.dm_exec_query_plan(s.plan_handle) p
                CROSS APPLY sys.dm_exec_plan_attributes(s.plan_handle) a
                WHERE a.attribute = 'dbid' AND CAST(a.value AS int) = DB_ID()
                    AND CHARINDEX(N'{fragment.Replace("'", "''")}', t.text) > 0
                    AND t.text NOT LIKE '%dm_exec_query_stats%'
                    AND p.query_plan IS NOT NULL
                ORDER BY s.last_execution_time DESC
                """);

            Assert.NotNull(plan);
            return plan;
        }

        /// <summary>Keeps what is logged through the services registered so far and afterwards.</summary>
        public static List<(LogLevel Level, string Text)> Logs(IServiceCollection services)
        {
            var log = new List<(LogLevel, string)>();
            services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddProvider(new Keeper(log)));

            return log;
        }

        private sealed class Keeper(List<(LogLevel, string)> log) : ILoggerProvider, ILogger
        {
            public ILogger CreateLogger(string categoryName) => this;

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => log.Add((logLevel, formatter(state, exception)));

            public void Dispose()
            {
            }
        }
    }
}
