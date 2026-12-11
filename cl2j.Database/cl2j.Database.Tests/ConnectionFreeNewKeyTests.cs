using cl2j.Database.DataAnnotations;
using cl2j.Database.Keys;
using Microsoft.Extensions.Logging;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     <c>DatabaseTable&lt;T&gt;.NewKey&lt;TKey&gt;()</c> on a view of a database makes the key in
    ///     memory, from the database's own command builder: it opens no connection.
    /// </summary>
    public class ConnectionFreeNewKeyTests
    {
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        [Fact]
        public async Task NewKey_of_TKey_on_a_database_opens_no_connection()
        {
            var database = new RecordingDatabase(new TestProviderCommandBuilder());

            var key = await database.Table<CfGeneratedRow>().NewKey<Guid>(Token);

            Assert.Equal(7, key.Version);
            Assert.Empty(database.Connections);
        }

        [Fact]
        public async Task NewKey_of_TKey_on_a_database_logs_a_failure_and_opens_no_connection()
        {
            var logger = new CountingLogger();
            var database = new RecordingDatabase(new TestProviderCommandBuilder(), logger: logger);

            await Assert.ThrowsAsync<InvalidOperationException>(() => database.Table<CfPlainRow>().NewKey<Guid>(Token));

            Assert.Equal([new Databases.DatabaseOptions().ExceptionLevel], logger.Levels);
            Assert.Empty(database.Connections);
        }

        [Fact]
        public async Task NewKey_of_TKey_on_a_database_honours_a_cancelled_token_and_logs_nothing()
        {
            var logger = new CountingLogger();
            var database = new RecordingDatabase(new TestProviderCommandBuilder(), logger: logger);
            using var source = new CancellationTokenSource();
            await source.CancelAsync();

            var task = database.Table<CfGeneratedRow>().NewKey<Guid>(source.Token);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
            Assert.True(task.IsCanceled);
            Assert.Empty(logger.Levels);
            Assert.Empty(database.Connections);
        }

        private sealed class CountingLogger : ILogger
        {
            public List<LogLevel> Levels { get; } = [];

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => Levels.Add(logLevel);
        }

        [Table("CfGenerated")]
        private sealed class CfGeneratedRow
        {
            [Column(KeyGenerator = typeof(GuidV7KeyGenerator))]
            public Guid Id { get; set; }
        }

        [Table("CfPlain")]
        private sealed class CfPlainRow
        {
            [Column(Key = KeyType.Key)]
            public Guid Id { get; set; }
        }
    }
}
