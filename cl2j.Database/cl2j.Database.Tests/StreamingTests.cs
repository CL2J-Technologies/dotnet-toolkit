using System.Data;
using System.Data.Common;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
using Microsoft.Extensions.Logging;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     The parts of <c>QueryStream</c> that need no server: what it logs, to which logger, what it
    ///     does to the command when the enumeration is left early, and what <c>IDatabase</c> logs and
    ///     releases around it. The behaviour against a real reader, on each provider, is in the
    ///     integration suite.
    /// </summary>
    public class StreamingTests
    {
        private sealed record LogEntry(LogLevel Level, Exception? Exception, string Message);

        private sealed class RecordingLogger(LogLevel minimum = LogLevel.Trace) : ILogger
        {
            public List<LogEntry> Entries { get; } = [];

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel >= minimum;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => Entries.Add(new LogEntry(logLevel, exception, formatter(state, exception)));
        }

        /// <summary>A database whose connections answer with the rows it is given, and that remembers the one it opened last.</summary>
        private sealed class StubDatabase(DatabaseOptions options, ILogger logger, params string[] columns)
            : BaseDatabase(new TestProviderCommandBuilder(), options, logger)
        {
            public RecordingDbConnection? Opened { get; private set; }

            public DataTable Rows { get; } = BuildTable(columns.Length == 0 ? ["Id", "Name"] : columns);

            public override Task<DbConnection> CreateConnection()
            {
                Opened = Attach(new RecordingDbConnection { ReaderShape = Rows }) as RecordingDbConnection;
                return Task.FromResult<DbConnection>(Opened!);
            }
        }

        private sealed class BrokenDatabase(DatabaseOptions options, ILogger logger) : BaseDatabase(options, logger)
        {
            public override Task<DbConnection> CreateConnection() => throw new InvalidOperationException("no server");
        }

        private sealed class UnsupportedDatabase(DatabaseOptions options, ILogger logger) : BaseDatabase(options, logger)
        {
            public override Task<DbConnection> CreateConnection() => Task.FromResult<DbConnection>(new UnsupportedConnection());
        }

        private static DataTable BuildTable(string[] columns)
        {
            var table = new DataTable();
            foreach (var column in columns)
                table.Columns.Add(column, typeof(string));
            return table;
        }

        private static StubDatabase CustomersDatabase(ILogger logger, DatabaseOptions? options = null, int count = 3)
        {
            var database = new StubDatabase(options ?? new DatabaseOptions(), logger);
            for (var i = 0; i < count; ++i)
                database.Rows.Rows.Add($"c{i}", $"name {i}");
            return database;
        }

        private static async Task<List<T>> Drain<T>(IAsyncEnumerable<T> stream)
        {
            List<T> list = [];
            await foreach (var item in stream)
                list.Add(item);
            return list;
        }

        [Fact]
        public async Task The_stream_is_traced_to_the_logger_and_level_of_the_database_that_opened_the_connection()
        {
            var logger = new RecordingLogger();
            var staticLogger = new RecordingLogger();
            var database = CustomersDatabase(logger, new DatabaseOptions { TraceLevel = LogLevel.Warning });
            await using var connection = await database.CreateConnection();
            var previous = StaticLogger;
            try
            {
                StaticLogger = staticLogger;

                var rows = await Drain(connection.QueryStream<Customer>("SELECT 1"));

                Assert.Equal(3, rows.Count);
                var entry = Assert.Single(logger.Entries);
                Assert.Equal(LogLevel.Warning, entry.Level);
                Assert.Contains("3 rows streamed", entry.Message, StringComparison.Ordinal);
                Assert.DoesNotContain("stopped early", entry.Message, StringComparison.Ordinal);
                Assert.Empty(staticLogger.Entries);
            }
            finally
            {
                StaticLogger = previous;
            }
        }

        [Fact]
        public async Task Leaving_early_cancels_the_command_and_says_so_in_the_trace()
        {
            var logger = new RecordingLogger();
            var database = CustomersDatabase(logger);
            await using var connection = await database.CreateConnection();

            await foreach (var _ in connection.QueryStream<Customer>("SELECT 1"))
                break;

            Assert.Equal(1, Assert.Single(database.Opened!.Commands).CancelCount);
            Assert.Contains("1 rows streamed, stopped early", Assert.Single(logger.Entries).Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task Running_to_the_end_does_not_cancel_the_command()
        {
            var database = CustomersDatabase(new RecordingLogger());
            await using var connection = await database.CreateConnection();

            await Drain(connection.QueryStream<Customer>("SELECT 1"));

            Assert.Equal(0, Assert.Single(database.Opened!.Commands).CancelCount);
        }

        [Fact]
        public async Task A_provider_that_cannot_cancel_does_not_change_how_the_enumeration_ends()
        {
            var database = CustomersDatabase(new RecordingLogger());
            await using var connection = await database.CreateConnection();
            var stream = connection.QueryStream<Customer>("SELECT 1");

            await using var enumerator = stream.GetAsyncEnumerator(TestContext.Current.CancellationToken);
            Assert.True(await enumerator.MoveNextAsync());
            database.Opened!.Commands.Single().CancelFailure = new NotSupportedException("no cancel here");

            //Disposing early is what asks the command to cancel; its refusal stays with the provider.
            await enumerator.DisposeAsync();

            Assert.Equal(1, database.Opened.Commands.Single().CancelCount);
        }

        [Fact]
        public async Task An_empty_result_streams_nothing_and_does_not_look_at_the_columns()
        {
            var database = new StubDatabase(new DatabaseOptions(), new RecordingLogger(), "Unrelated");
            await using var connection = await database.CreateConnection();

            Assert.Empty(await Drain(connection.QueryStream<Customer>("SELECT 1")));
        }

        [Fact]
        public async Task An_empty_result_is_traced_too()
        {
            var logger = new RecordingLogger();
            var database = CustomersDatabase(logger, count: 0);
            await using var connection = await database.CreateConnection();

            Assert.Empty(await Drain(connection.QueryStream<Customer>("SELECT 1")));

            Assert.Contains("0 rows streamed", Assert.Single(logger.Entries).Message, StringComparison.Ordinal);
        }

        /// <summary>
        ///     What a class written against the interface before streaming existed looks like: it
        ///     implements the members it knew and nothing named <c>QueryStream</c>, so every
        ///     <c>QueryStream</c> call lands on the interface's default.
        /// </summary>
        private sealed class LegacyDatabase(params Customer[] rows) : IDatabase
        {
            public List<string> Calls { get; } = [];

            public Task<List<T>> Query<T>() => Record<T>("Query()");
            public Task<List<T>> Query<T>(string sql, object? param = null) => Record<T>($"Query({sql})");
            public Task<List<T>> Query<T>(object? param) => Record<T>("Query(param)");

            private Task<List<T>> Record<T>(string call)
            {
                Calls.Add(call);
                return Task.FromResult(rows.Cast<T>().ToList());
            }

            public Task<DbConnection> CreateConnection() => throw new NotSupportedException();
            public Task<int> Execute(string sql, object? param = null) => throw new NotSupportedException();
            public Task<string> NewKey<T>() => throw new NotSupportedException();
            public Task<T> Insert<T>(T t) where T : class => throw new NotSupportedException();
            public Task<T> Update<T>(T t) where T : class => throw new NotSupportedException();
            public Task Update<T, TValue>(T t, string columnName, TValue value) where T : class => throw new NotSupportedException();
            public Task DeleteKey<T>(object key) where T : class => throw new NotSupportedException();
            public Task<string> BuildSelectStatement<T>(string? sqlStatement = null) => throw new NotSupportedException();
            public Task<T?> QuerySingle<T>(string sql, object? param = null) => throw new NotSupportedException();
            public Task<T?> QuerySingle<T>(object param) => throw new NotSupportedException();
            public Task<List<T>> QueryKeys<T>(IEnumerable<string> keys) => throw new NotSupportedException();
            public Task<bool> Exists<T>(object param) => throw new NotSupportedException();
        }

        [Fact]
        public async Task An_implementation_without_QueryStream_gets_the_default_that_returns_the_rows_of_each_matching_query()
        {
            var legacy = new LegacyDatabase(new Customer { Id = "a" }, new Customer { Id = "b" });
            IDatabase database = legacy;
            var token = TestContext.Current.CancellationToken;

            var all = await Drain(database.QueryStream<Customer>(token));
            var bySql = await Drain(database.QueryStream<Customer>("SELECT 1", new { Id = "a" }, token));
            var byExample = await Drain(database.QueryStream<Customer>(new { Id = "a" }, token));

            Assert.Equal(["a", "b"], all.Select(c => c.Id));
            Assert.Equal(2, bySql.Count);
            Assert.Equal(2, byExample.Count);
            Assert.Equal(["Query()", "Query(SELECT 1)", "Query(param)"], legacy.Calls);
        }

        [Fact]
        public async Task The_default_does_not_run_the_query_until_the_first_row_is_requested()
        {
            var legacy = new LegacyDatabase(new Customer { Id = "a" });
            IDatabase database = legacy;

            var stream = database.QueryStream<Customer>(TestContext.Current.CancellationToken);

            Assert.Empty(legacy.Calls);
            Assert.Single(await Drain(stream));
            Assert.Single(legacy.Calls);
        }

        [Fact]
        public async Task The_default_checks_the_token_before_the_query_and_between_rows()
        {
            var legacy = new LegacyDatabase(new Customer { Id = "a" }, new Customer { Id = "b" }, new Customer { Id = "c" });
            IDatabase database = legacy;

            using var cancelled = new CancellationTokenSource();
            await cancelled.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Drain(database.QueryStream<Customer>(cancelled.Token)));
            Assert.Empty(legacy.Calls);

            using var midway = new CancellationTokenSource();
            var seen = new List<string>();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            {
                await foreach (var customer in database.QueryStream<Customer>(midway.Token))
                {
                    seen.Add(customer.Id);
                    await midway.CancelAsync();
                }
            });
            Assert.Equal(["a"], seen);
        }

        [Fact]
        public async Task The_default_takes_the_token_given_to_WithCancellation()
        {
            IDatabase database = new LegacyDatabase(new Customer { Id = "a" }, new Customer { Id = "b" });
            using var cts = new CancellationTokenSource();
            var seen = 0;

            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            {
                await foreach (var _ in database.QueryStream<Customer>(TestContext.Current.CancellationToken).WithCancellation(cts.Token))
                {
                    ++seen;
                    await cts.CancelAsync();
                }
            });

            Assert.Equal(1, seen);
        }

        [Fact]
        public async Task A_missing_column_fails_on_the_first_request()
        {
            var database = new StubDatabase(new DatabaseOptions(), new RecordingLogger(), "Id");
            database.Rows.Rows.Add("a");
            await using var connection = await database.CreateConnection();

            var stream = connection.QueryStream<Customer>("SELECT 1");

            //Lazy: nothing has run, so nothing has failed yet.
            await Assert.ThrowsAnyAsync<Exception>(() => Drain(stream));
        }

        public static TheoryData<string, Func<IDatabase, IAsyncEnumerable<Customer>>> Streams => new()
        {
            { "QueryStream()", db => db.QueryStream<Customer>() },
            { "QueryStream(sql)", db => db.QueryStream<Customer>("SELECT 1", new { Id = "a" }) },
            { "QueryStream(param)", db => db.QueryStream<Customer>(new { Id = "a" }) },
        };

        [Theory]
        [MemberData(nameof(Streams))]
        public async Task A_stream_through_the_database_yields_the_rows_and_closes_the_connection(string operation, Func<IDatabase, IAsyncEnumerable<Customer>> stream)
        {
            var logger = new RecordingLogger();
            var database = CustomersDatabase(logger);
            var rows = await Drain(stream(database));

            Assert.Equal(3, rows.Count);
            Assert.True(database.Opened!.WasDisposed);
            Assert.NotEmpty(operation);
            Assert.DoesNotContain(logger.Entries, e => e.Exception is not null);
        }

        [Theory]
        [MemberData(nameof(Streams))]
        public async Task A_failure_to_create_the_connection_is_logged_at_the_exception_level_and_rethrown(string operation, Func<IDatabase, IAsyncEnumerable<Customer>> stream)
        {
            var logger = new RecordingLogger();
            var database = new BrokenDatabase(new DatabaseOptions { ExceptionLevel = LogLevel.Warning }, logger);

            var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => Drain(stream(database)));

            var entry = Assert.Single(logger.Entries);
            Assert.Equal(LogLevel.Warning, entry.Level);
            Assert.Same(thrown, entry.Exception);
            Assert.Contains("QueryStream<Customer> - Exception thrown", entry.Message, StringComparison.Ordinal);
            Assert.NotEmpty(operation);
        }

        [Theory]
        [MemberData(nameof(Streams))]
        public async Task A_connection_no_builder_supports_fails_the_same_way(string operation, Func<IDatabase, IAsyncEnumerable<Customer>> stream)
        {
            var logger = new RecordingLogger();
            var database = new UnsupportedDatabase(new DatabaseOptions(), logger);

            await Assert.ThrowsAnyAsync<Exception>(() => Drain(stream(database)));

            Assert.Single(logger.Entries);
            Assert.NotEmpty(operation);
        }

        [Fact]
        public async Task A_failure_while_reading_is_logged_with_the_statement_and_rethrown()
        {
            var logger = new RecordingLogger();
            var database = new StubDatabase(new DatabaseOptions(), logger, "Id");
            database.Rows.Rows.Add("a");

            var thrown = await Assert.ThrowsAnyAsync<Exception>(() => Drain(database.QueryStream<Customer>("SELECT broken", new { Id = "a" }, TestContext.Current.CancellationToken)));

            var entry = Assert.Single(logger.Entries, e => e.Exception is not null);
            Assert.Same(thrown, entry.Exception);
            Assert.Contains("sql=SELECT broken", entry.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task A_failure_is_not_logged_when_its_level_is_not_enabled()
        {
            var logger = new RecordingLogger(LogLevel.Critical);
            var database = new BrokenDatabase(new DatabaseOptions { ExceptionLevel = LogLevel.Debug }, logger);

            await Assert.ThrowsAsync<InvalidOperationException>(() => Drain(database.QueryStream<Customer>(TestContext.Current.CancellationToken)));

            Assert.Empty(logger.Entries);
        }

        [Fact]
        public async Task A_cancellation_the_caller_asked_for_is_not_logged_as_a_failure()
        {
            var logger = new RecordingLogger();
            var database = CustomersDatabase(logger);
            using var cts = new CancellationTokenSource();
            await cts.CancelAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Drain(database.QueryStream<Customer>(cts.Token)));

            Assert.DoesNotContain(logger.Entries, e => e.Exception is not null);
        }

        [Fact]
        public async Task The_database_disposes_the_enumerator_and_the_connection_when_the_loop_is_left()
        {
            var database = CustomersDatabase(new RecordingLogger());

            await foreach (var _ in database.QueryStream<Customer>(TestContext.Current.CancellationToken))
                break;

            Assert.Equal(1, Assert.Single(database.Opened!.Commands).CancelCount);
            Assert.True(database.Opened.WasDisposed);
        }

#pragma warning disable CS0618 // The static state is what the fallback reads, so the test has to set it.
        private static ILogger? StaticLogger
        {
            get => ConnectionExtensions.Logger;
            set => ConnectionExtensions.Logger = value;
        }
#pragma warning restore CS0618
    }
}
