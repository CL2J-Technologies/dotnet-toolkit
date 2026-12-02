using System.Data.Common;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
using Microsoft.Extensions.Logging;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     What a connection carries when a database registered through dependency injection opened
    ///     it: the <c>DbConnection</c> extensions read that database's command builder, options and
    ///     logger instead of the process-wide static ones, which is what lets two configurations
    ///     coexist.
    /// </summary>
    public class DatabaseContextTests
    {
        private sealed record LogEntry(LogLevel Level, string Message);

        private sealed class RecordingLogger : ILogger
        {
            public List<LogEntry> Entries { get; } = [];

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => Entries.Add(new LogEntry(logLevel, formatter(state, exception)));
        }

        /// <summary>A database that opens a <see cref="RecordingDbConnection"/> and attaches its own configuration to it.</summary>
        private sealed class StubDatabase(ICommandBuilder commandBuilder, DatabaseOptions options, ILogger logger)
            : BaseDatabase(commandBuilder, options, logger)
        {
            public override Task<DbConnection> CreateConnection() => Task.FromResult(Attach(new RecordingDbConnection()));
        }

        /// <summary>A database built the old way, without a command builder.</summary>
        private sealed class LegacyDatabase(DatabaseOptions options, ILogger logger) : BaseDatabase(options, logger)
        {
            public override Task<DbConnection> CreateConnection() => Task.FromResult(Attach(new RecordingDbConnection()));
        }

        [Fact]
        public async Task A_connection_resolves_the_command_builder_of_the_database_that_opened_it()
        {
            var builder = new TestProviderCommandBuilder();
            var database = new StubDatabase(builder, new DatabaseOptions(), new RecordingLogger());

            await using var connection = await database.CreateConnection();

            //Other tests may have registered a builder for this connection type; the attached one still wins.
            Assert.Same(builder, CommandBuilderFactory.GetCommandBuilder(connection));
        }

        [Fact]
        public async Task A_connection_reads_the_options_of_the_database_that_opened_it()
        {
            var options = new DatabaseOptions { BulkInsertTimeout = TimeSpan.FromSeconds(123) };
            var database = new StubDatabase(new TestProviderCommandBuilder(), options, new RecordingLogger());

            await using var connection = await database.CreateConnection();

            Assert.Same(options, connection.GetDatabaseOptions());
        }

        [Fact]
        public async Task A_connection_without_a_context_falls_back_to_the_static_options()
        {
            var previous = StaticOptions;
            var staticOptions = new DatabaseOptions { BulkInsertTimeout = TimeSpan.FromSeconds(7) };
            try
            {
                StaticOptions = staticOptions;
                await using var plain = new RecordingDbConnection();
                await using var fromLegacy = await new LegacyDatabase(new DatabaseOptions(), new RecordingLogger()).CreateConnection();

                Assert.Same(staticOptions, plain.GetDatabaseOptions());
                //A database built without a command builder attaches nothing: its connections keep
                //using the static configuration, exactly as before.
                Assert.Same(staticOptions, fromLegacy.GetDatabaseOptions());
            }
            finally
            {
                StaticOptions = previous;
            }
        }

        [Fact]
        public async Task The_statements_of_a_connection_are_traced_to_the_logger_and_level_of_its_database()
        {
            var logger = new RecordingLogger();
            var database = new StubDatabase(new TestProviderCommandBuilder(), new DatabaseOptions { TraceLevel = LogLevel.Warning }, logger);
            var staticLogger = new RecordingLogger();
            var previous = StaticLogger;
            try
            {
                StaticLogger = staticLogger;
                await using var connection = await database.CreateConnection();

                await connection.CreateTable<Customer>();

                var entry = Assert.Single(logger.Entries);
                Assert.Equal(LogLevel.Warning, entry.Level);
                Assert.Contains("CREATE TABLE", entry.Message, StringComparison.OrdinalIgnoreCase);
                Assert.Empty(staticLogger.Entries);
            }
            finally
            {
                StaticLogger = previous;
            }
        }

        [Fact]
        public async Task The_statements_of_a_connection_without_a_context_are_traced_to_the_static_logger()
        {
            var staticLogger = new RecordingLogger();
            var previousLogger = StaticLogger;
            var previousOptions = StaticOptions;
            try
            {
                StaticLogger = staticLogger;
                StaticOptions = new DatabaseOptions { TraceLevel = LogLevel.Critical };
                CommandBuilderFactory.Register(new TestProviderCommandBuilder());
                await using var connection = new RecordingDbConnection();

                await connection.CreateTable<Customer>();

                var entry = Assert.Single(staticLogger.Entries);
                Assert.Equal(LogLevel.Critical, entry.Level);
                Assert.Contains("CREATE TABLE", entry.Message, StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                StaticLogger = previousLogger;
                StaticOptions = previousOptions;
            }
        }

        [Fact]
        public async Task Two_databases_side_by_side_each_keep_their_own_configuration()
        {
            var firstLogger = new RecordingLogger();
            var secondLogger = new RecordingLogger();
            var firstBuilder = new TestProviderCommandBuilder();
            var secondBuilder = new TestProviderCommandBuilder();
            var first = new StubDatabase(firstBuilder, new DatabaseOptions { TraceLevel = LogLevel.Debug }, firstLogger);
            var second = new StubDatabase(secondBuilder, new DatabaseOptions { TraceLevel = LogLevel.Error }, secondLogger);

            await using var firstConnection = await first.CreateConnection();
            await using var secondConnection = await second.CreateConnection();
            await firstConnection.CreateTable<Customer>();
            await secondConnection.CreateTable<Customer>();

            Assert.Same(firstBuilder, CommandBuilderFactory.GetCommandBuilder(firstConnection));
            Assert.Same(secondBuilder, CommandBuilderFactory.GetCommandBuilder(secondConnection));
            Assert.Equal(LogLevel.Debug, Assert.Single(firstLogger.Entries).Level);
            Assert.Equal(LogLevel.Error, Assert.Single(secondLogger.Entries).Level);
        }

        [Fact]
        public void A_database_needs_a_command_builder_when_it_is_given_the_option()
        {
            Assert.Throws<ArgumentNullException>(() => new StubDatabase(null!, new DatabaseOptions(), new RecordingLogger()));
        }

        [Fact]
        public void GetDatabaseOptions_refuses_a_null_connection()
        {
            Assert.Throws<ArgumentNullException>(() => DatabaseConnectionContext.GetDatabaseOptions(null!));
        }

#pragma warning disable CS0618 // The static state is what the fallback reads, so the tests have to set it.
        private static DatabaseOptions StaticOptions
        {
            get => ConnectionExtensions.DatabaseOptions;
            set => ConnectionExtensions.DatabaseOptions = value;
        }

        private static ILogger? StaticLogger
        {
            get => ConnectionExtensions.Logger;
            set => ConnectionExtensions.Logger = value;
        }
#pragma warning restore CS0618
    }
}
