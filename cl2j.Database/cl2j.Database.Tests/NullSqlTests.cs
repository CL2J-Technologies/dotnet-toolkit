using cl2j.Database.Databases;
using Microsoft.Extensions.Logging;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     A <c>null</c> where the SQL text belongs, on the raw SQL operations of a database and of a
    ///     session. <c>db.QueryStream&lt;T&gt;(default)</c> binds here once the entity forms are gone (it
    ///     bound to a token before): the driver must never be handed a null text.
    /// </summary>
    public class NullSqlTests
    {
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        public static TheoryData<string> Operations => new("Query", "QuerySingle", "QueryStream", "Execute");

        private static async Task Enumerate(IAsyncEnumerable<Parcel> stream)
        {
            await foreach (var _ in stream.WithCancellation(Token))
            {
            }
        }

        [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1859:Use concrete types when possible for improved performance", Justification = "The operations are called through IDatabase on purpose.")]
        private static Task RunOnDatabase(IDatabase database, string operation)
            => operation switch
            {
                "Query" => database.Query<Parcel>(null!),
                "QuerySingle" => database.QuerySingle<Parcel>(null!),
                "Execute" => database.Execute(null!),
                _ => Enumerate(database.QueryStream<Parcel>(null!, null, Token)),
            };

        private static Task RunOnSession(IDatabaseSession session, string operation)
            => operation switch
            {
                "Query" => session.Query<Parcel>(null!, null, Token),
                "QuerySingle" => session.QuerySingle<Parcel>(null!, null, Token),
                "Execute" => session.Execute(null!, null, Token),
                _ => Enumerate(session.QueryStream<Parcel>(null!, null, Token)),
            };

        [Theory]
        [MemberData(nameof(Operations))]
        public async Task A_database_refuses_a_null_text_and_sends_nothing(string operation)
        {
            var database = new RecordingDatabase(new TestProviderCommandBuilder());

            var thrown = await Assert.ThrowsAsync<ArgumentNullException>(() => RunOnDatabase(database, operation));

            Assert.Equal("sql", thrown.ParamName);
            Assert.All(database.Connections, c => Assert.Empty(c.Commands));
        }

        [Theory]
        [MemberData(nameof(Operations))]
        public async Task A_session_refuses_a_null_text_and_sends_nothing(string operation)
        {
            var database = new RecordingDatabase(new TestProviderCommandBuilder());
            var connection = database.Open();
            await using var session = database.Use(connection);

            var thrown = await Assert.ThrowsAsync<ArgumentNullException>(() => RunOnSession(session, operation));

            Assert.Equal("sql", thrown.ParamName);
            Assert.Empty(connection.Commands);
        }

        private sealed class RecordingLogger : ILogger
        {
            public int Entries { get; private set; }

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => Entries++;
        }

        [Theory]
        [InlineData("Query")]
        [InlineData("QuerySingle")]
        [InlineData("Execute")]
        public async Task A_database_refuses_a_null_text_before_it_opens_a_connection_and_logs_no_failure(string operation)
        {
            var logger = new RecordingLogger();
            var database = new RecordingDatabase(new TestProviderCommandBuilder(), logger: logger);

            var thrown = await Assert.ThrowsAsync<ArgumentNullException>(() => RunOnDatabase(database, operation));

            Assert.Equal("sql", thrown.ParamName);
            Assert.Empty(database.Connections);
            Assert.Equal(0, logger.Entries);
        }

        [Fact]
        public async Task A_database_stream_refuses_a_null_text_before_it_creates_a_connection()
        {
            var database = new RecordingDatabase(new TestProviderCommandBuilder());

            var thrown = await Assert.ThrowsAsync<ArgumentNullException>(() => RunOnDatabase(database, "QueryStream"));

            Assert.Equal("sql", thrown.ParamName);
            Assert.Empty(database.Connections);
        }

        [Fact]
        public async Task A_stream_over_a_null_text_fails_when_it_is_enumerated_not_when_it_is_made()
        {
            var database = new RecordingDatabase(new TestProviderCommandBuilder());
            await using var session = database.Use(database.Open());

            var onDatabase = database.QueryStream<Parcel>(null!, null, Token);
            var onSession = session.QueryStream<Parcel>(null!, null, Token);

            await Assert.ThrowsAsync<ArgumentNullException>(() => Enumerate(onDatabase));
            await Assert.ThrowsAsync<ArgumentNullException>(() => Enumerate(onSession));
        }
    }
}
