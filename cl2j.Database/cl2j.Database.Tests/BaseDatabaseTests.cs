using cl2j.Database.Databases;
using Microsoft.Extensions.Logging;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     What <see cref="BaseDatabase"/> does around a failing call, which is everything it can do
    ///     without a server: every operation opens a connection, and when that cannot work the
    ///     exception must be logged at the configured level and reach the caller unchanged. The
    ///     successful paths belong to the integration tests.
    /// </summary>
    public class BaseDatabaseTests
    {
        private sealed record LogEntry(LogLevel Level, Exception? Exception, string Message);

        private sealed class RecordingLogger(LogLevel minimum) : ILogger
        {
            public List<LogEntry> Entries { get; } = [];

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel >= minimum;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => Entries.Add(new LogEntry(logLevel, exception, formatter(state, exception)));
        }

        private sealed class UnsupportedDatabase(DatabaseOptions options, ILogger logger)
            : BaseDatabase(new TestProviderCommandBuilder(), options, logger)
        {
            protected override Task<System.Data.Common.DbConnection> CreateConnection()
                => Task.FromResult<System.Data.Common.DbConnection>(new UnsupportedConnection());
        }

        private sealed class BrokenDatabase(DatabaseOptions options, ILogger logger)
            : BaseDatabase(new TestProviderCommandBuilder(), options, logger)
        {
            protected override Task<System.Data.Common.DbConnection> CreateConnection()
                => throw new InvalidOperationException("no server");
        }

        public static TheoryData<string, Func<IDatabase, Task>> Operations => new()
        {
            { "Query", db => db.Table<Customer>().Query() },
            { "Query(sql)", db => db.Query<Customer>("SELECT 1", new { Id = "a" }) },
            { "Query(param)", db => db.Table<Customer>().Query(new { Id = "a" }) },
            { "QuerySingle(sql)", db => db.QuerySingle<Customer>("SELECT 1", new { Id = "a" }) },
            { "QuerySingle(param)", db => db.Table<Customer>().QuerySingle(new { Id = "a" }) },
            { "QueryKeys", db => db.Table<Customer>().QueryKeys(["a"]) },
            { "Exists", db => db.Table<Customer>().Exists(new { Id = "a" }) },
            { "NewKey", db => db.Table<Customer>().NewKey() },
            { "Insert", db => db.Table<Customer>().Insert(new Customer { Id = "a" }) },
            { "Update", db => db.Table<Customer>().Update(new Customer { Id = "a" }) },
            { "UpdateColumn", db => db.Table<Customer>().UpdateColumn(new Customer { Id = "a" }, "Name", "b") },
            { "DeleteKey", db => db.Table<Customer>().DeleteKey("a") },
            { "BuildSelectStatement", db => db.Table<Customer>().BuildSelectStatement() },
            { "Execute", db => db.Execute("DELETE FROM Customer", new { Id = "a" }) },
            { "OpenSession", db => db.OpenSession() },
            { "BeginTransaction", db => db.BeginTransaction() },
            { "Sql.Query", db => db.Sql($"SELECT 1 WHERE Id = {"a"}").Query<Customer>() },
            { "Sql.QuerySingle", db => db.Sql($"SELECT 1 WHERE Id = {"a"}").QuerySingle<Customer>() },
            { "Sql.QueryStream", db => db.Sql($"SELECT 1 WHERE Id = {"a"}").QueryStream<Customer>().GetAsyncEnumerator().MoveNextAsync().AsTask() },
            { "Sql.Execute", db => db.Sql($"DELETE FROM Customer WHERE Id = {"a"}").Execute() },
        };

        [Theory]
        [MemberData(nameof(Operations))]
        public async Task A_failure_is_logged_at_the_exception_level_and_rethrown(string operation, Func<IDatabase, Task> call)
        {
            var logger = new RecordingLogger(LogLevel.Trace);
            var options = new DatabaseOptions { ExceptionLevel = LogLevel.Warning };

            var thrown = await Assert.ThrowsAnyAsync<Exception>(() => call(new UnsupportedDatabase(options, logger)));

            var entry = Assert.Single(logger.Entries);
            //The operation names the failure: a Func has no name of its own to report.
            Assert.True(entry.Level == LogLevel.Warning, $"{operation} logged at {entry.Level}");
            Assert.Same(thrown, entry.Exception);
            Assert.Contains("Exception thrown", entry.Message, StringComparison.Ordinal);
        }

        [Theory]
        [MemberData(nameof(Operations))]
        public async Task A_failure_is_still_thrown_when_its_level_is_not_enabled(string operation, Func<IDatabase, Task> call)
        {
            var logger = new RecordingLogger(LogLevel.Critical);
            var options = new DatabaseOptions { ExceptionLevel = LogLevel.Debug };

            await Assert.ThrowsAnyAsync<Exception>(() => call(new UnsupportedDatabase(options, logger)));

            Assert.True(logger.Entries.Count == 0, $"{operation} logged {logger.Entries.Count} entries");
        }

        public static TheoryData<Func<IDatabase, Task>, string> RawSqlOperations => new()
        {
            { db => db.Query<Customer>("SELECT 1", null, TestContext.Current.CancellationToken), "Database.Query<Customer> - Exception thrown" },
            { db => db.QuerySingle<Customer>("SELECT 1", null, TestContext.Current.CancellationToken), "Database.QuerySingle<Customer> - Exception thrown" },
            { db => db.Execute("DELETE FROM Customer", null, TestContext.Current.CancellationToken), "Database.Execute - Exception thrown" },
        };

        [Theory]
        [MemberData(nameof(RawSqlOperations))]
        public async Task A_raw_sql_failure_is_logged_under_the_name_of_the_member_that_failed(Func<IDatabase, Task> call, string expected)
        {
            var logger = new RecordingLogger(LogLevel.Trace);

            await Assert.ThrowsAnyAsync<Exception>(() => call(new UnsupportedDatabase(new DatabaseOptions(), logger)));

            Assert.StartsWith(expected, Assert.Single(logger.Entries).Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task A_raw_query_is_traced_with_its_row_count_under_the_name_of_the_member()
        {
            var logger = new RecordingLogger(LogLevel.Trace);
            var database = new RecordingDatabase(new TestProviderCommandBuilder(), new DatabaseOptions { TraceLevel = LogLevel.Information }, logger);

            var rows = await database.Query<Parcel>("SELECT 1", new { Id = 3 }, TestContext.Current.CancellationToken);

            Assert.Empty(rows);
            var entry = Assert.Single(logger.Entries);
            Assert.Equal(LogLevel.Information, entry.Level);
            Assert.StartsWith("Query<Parcel>(", entry.Message, StringComparison.Ordinal);
            Assert.Contains("-> 0 [", entry.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task A_failure_to_create_the_connection_reaches_the_caller_as_it_is()
        {
            var logger = new RecordingLogger(LogLevel.Trace);

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => new BrokenDatabase(new DatabaseOptions(), logger).Table<Customer>().Query(TestContext.Current.CancellationToken));

            Assert.Equal("no server", ex.Message);
            Assert.Same(ex, Assert.Single(logger.Entries).Exception);
        }
    }
}
