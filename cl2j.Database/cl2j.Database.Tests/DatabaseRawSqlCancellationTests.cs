using System.Data.Common;
using cl2j.Database.Databases;
using Microsoft.Extensions.Logging;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     The token of <c>IDatabase.Execute</c>, <c>Query</c> and <c>QuerySingle</c>, as the table
    ///     operations, the sessions and <c>QueryStream</c> take one: a cancelled token stops the call
    ///     before it opens a connection, a token cancelled on the way stops it, and neither is logged
    ///     as a failure of the database.
    /// </summary>
    public class DatabaseRawSqlCancellationTests
    {
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        private sealed class CountingLogger : ILogger
        {
            public int Entries { get; private set; }

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => Entries++;
        }

        //Cancels the caller's token as the connection is made: the command that follows must see it.
        private sealed class CancellingDatabase(CancellationTokenSource source, ILogger logger)
            : BaseDatabase(new TestProviderCommandBuilder(), new DatabaseOptions(), logger)
        {
            protected override Task<DbConnection> CreateConnection()
            {
                source.Cancel();
                return Task.FromResult<DbConnection>(new RecordingDbConnection());
            }
        }

        public static TheoryData<string> Operations => new("Execute", "Query", "QuerySingle");

        private static Task Run(IDatabase database, string operation, CancellationToken token)
            => operation switch
            {
                "Execute" => database.Execute("DELETE FROM t", null, token),
                "Query" => database.Query<Parcel>("SELECT 1", null, token),
                _ => database.QuerySingle<Parcel>("SELECT 1", null, token),
            };

        [Theory]
        [MemberData(nameof(Operations))]
        public async Task A_cancelled_token_stops_the_call_before_a_connection_is_opened(string operation)
        {
            var logger = new CountingLogger();
            var database = new RecordingDatabase(new TestProviderCommandBuilder(), logger: logger);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(database, operation, new CancellationToken(true)));

            Assert.Empty(database.Connections);
            Assert.Equal(0, logger.Entries);
        }

        [Theory]
        [MemberData(nameof(Operations))]
        public async Task A_token_cancelled_on_the_way_stops_the_call_and_is_not_logged(string operation)
        {
            using var source = new CancellationTokenSource();
            var logger = new CountingLogger();
            var database = new CancellingDatabase(source, logger);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(database, operation, source.Token));

            Assert.Equal(0, logger.Entries);
        }

        [Fact]
        public async Task A_token_that_is_not_cancelled_leaves_the_call_as_it_was()
        {
            var database = new RecordingDatabase(new TestProviderCommandBuilder()) { Configure = c => c.RowsAffected = 4 };

            Assert.Equal(4, await database.Execute("DELETE FROM t", null, Token));
        }
    }
}
