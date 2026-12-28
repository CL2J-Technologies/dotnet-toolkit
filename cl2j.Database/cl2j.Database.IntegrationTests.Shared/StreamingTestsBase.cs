using System.Data.Common;
using System.Diagnostics;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;
using cl2j.Database.Helpers;
using Xunit;
using cl2j.Database.Keys;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     <c>QueryStream</c>, on a session and its table views and through <c>IDatabase</c>: rows
    ///     arrive one at a time while the reader is open, and everything the enumeration opened is
    ///     released however it ends. "Released" is checked on a real server the only way that shows:
    ///     the same connection runs another command afterwards (a connection with a reader still open
    ///     refuses one), and a hundred abandoned enumerations through <c>IDatabase</c> do not exhaust
    ///     the pool.
    /// </summary>
    public abstract class StreamingTestsBase(IDatabaseFixture fixture) : IAsyncLifetime
    {
        /// <summary>Enough rows that reading them all into a list would be the thing to avoid.</summary>
        private const int LargeCount = 20_000;

        /// <summary>One more than the default pool size of every driver under test.</summary>
        private const int AbandonedStreams = 120;

        public async ValueTask InitializeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<StreamRow>().DropTableIfExists(CancellationToken.None);
            await session.Table<StreamRow>().CreateTable();
        }

        public async ValueTask DisposeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<StreamRow>().DropTableIfExists(CancellationToken.None);
            GC.SuppressFinalize(this);
        }

        private async Task Fill(DbConnection connection, int count)
        {
            var rows = new List<StreamRow>(count);
            for (var i = 0; i < count; i++)
                rows.Add(new StreamRow { Id = $"s{i:D6}", Position = i, Payload = new string('x', 100) });
            await fixture.Database.Use(connection).Table<StreamRow>().BulkInsert(rows);
        }

        //Raw SQL is written with SQL Server's [Name] quoting and rewritten to the provider's.
        private string Ordered(DbConnection connection)
            => TestSql.Quote(fixture, "SELECT [Id],[Position],[Payload] FROM [StreamRow] ORDER BY [Position]");

        private async Task<DbConnection> OpenFilled(int count)
        {
            var connection = await fixture.OpenAsync();
            await Fill(connection, count);
            return connection;
        }

        [Fact]
        [Exercises("IDatabaseSession.QueryStream<T>(String, Object, CancellationToken)")]
        public async Task A_large_result_is_streamed_in_order_and_complete()
        {
            await using var connection = await OpenFilled(LargeCount);
            var session = fixture.Database.Use(connection);

            var expected = 0;
            await foreach (var row in session.QueryStream<StreamRow>(Ordered(connection)))
            {
                Assert.Equal(expected, row.Position);
                Assert.Equal($"s{expected:D6}", row.Id);
                Assert.Equal(100, row.Payload.Length);
                ++expected;
            }

            Assert.Equal(LargeCount, expected);
        }

        [Fact]
        public async Task The_first_rows_are_available_before_the_rest_have_been_read()
        {
            await using var connection = await OpenFilled(LargeCount);
            var session = fixture.Database.Use(connection);

            await using var enumerator = session.QueryStream<StreamRow>(Ordered(connection)).GetAsyncEnumerator();

            Assert.True(await enumerator.MoveNextAsync());
            Assert.Equal(0, enumerator.Current.Position);
            Assert.True(await enumerator.MoveNextAsync());
            Assert.Equal(1, enumerator.Current.Position);
        }

        [Fact]
        [Exercises("IDatabaseTable`1.QueryStream(Object, CancellationToken)")]
        public async Task Streaming_by_example_builds_the_statement_from_the_parameter()
        {
            await using var connection = await OpenFilled(10);
            var session = fixture.Database.Use(connection);

            var positions = new List<int>();
            await foreach (var row in session.Table<StreamRow>().QueryStream(new { Position = 7 }))
                positions.Add(row.Position);

            Assert.Equal([7], positions);
        }

        [Fact]
        public async Task Streaming_without_a_statement_reads_the_whole_table()
        {
            await using var connection = await OpenFilled(25);
            var session = fixture.Database.Use(connection);

            var count = 0;
            await foreach (var _ in session.Table<StreamRow>().QueryStream())
                ++count;

            Assert.Equal(25, count);
        }

        [Fact]
        [Exercises("IDatabaseSession.QueryStream<T>(String, Object, CancellationToken)")]
        public async Task Parameters_are_bound_and_the_transaction_is_honoured()
        {
            await using var connection = await OpenFilled(10);
            await using var transaction = await connection.BeginTransactionAsync();

            //Visible to the transaction that wrote it, and only to it.
            await fixture.Database.Use(connection, transaction).Table<StreamRow>().Insert(new StreamRow { Id = "inside", Position = 99, Payload = "t" }, CancellationToken.None);
            var sql = TestSql.Quote(fixture, "SELECT [Id],[Position],[Payload] FROM [StreamRow] WHERE [Position] >= @Position ORDER BY [Position]");

            var seen = new List<int>();
            await foreach (var row in fixture.Database.Use(connection, transaction).QueryStream<StreamRow>(sql, new { Position = 8 }, CancellationToken.None))
                seen.Add(row.Position);
            await transaction.RollbackAsync();

            Assert.Equal([8, 9, 99], seen);
        }

        [Fact]
        public async Task An_empty_result_is_an_empty_stream()
        {
            await using var connection = await OpenFilled(3);
            var session = fixture.Database.Use(connection);
            var sql = TestSql.Quote(fixture, "SELECT [Id],[Position],[Payload] FROM [StreamRow] WHERE [Position] > @Position");

            var count = 0;
            await foreach (var _ in session.QueryStream<StreamRow>(sql, new { Position = 1000 }))
                ++count;

            Assert.Equal(0, count);
            //Nothing is left open on it.
            Assert.Equal(3, (await session.Table<StreamRow>().Query()).Count);
        }

        [Fact]
        public async Task An_empty_result_ignores_the_columns_it_lacks_as_a_list_does()
        {
            await using var connection = await OpenFilled(1);
            var session = fixture.Database.Use(connection);
            var sql = TestSql.Quote(fixture, "SELECT [Id] FROM [StreamRow] WHERE [Position] > @Position");

            var count = 0;
            await foreach (var _ in session.QueryStream<StreamRow>(sql, new { Position = 1000 }))
                ++count;

            Assert.Equal(0, count);
        }

        [Fact]
        public async Task A_missing_column_fails_on_the_first_row_naming_it()
        {
            await using var connection = await OpenFilled(3);
            var session = fixture.Database.Use(connection);
            var sql = TestSql.Quote(fixture, "SELECT [Id] FROM [StreamRow]");

            var ex = await Record.ExceptionAsync(async () =>
            {
                await foreach (var _ in session.QueryStream<StreamRow>(sql))
                {
                }
            });

            Assert.NotNull(ex);
            Assert.Contains("Position", ex.Message, StringComparison.OrdinalIgnoreCase);
            //And it does not leave the reader open.
            Assert.Equal(3, (await session.Table<StreamRow>().Query()).Count);
        }

        [Fact]
        public async Task Leaving_the_loop_early_releases_the_reader_so_the_connection_can_be_used_again()
        {
            await using var connection = await OpenFilled(LargeCount);
            var session = fixture.Database.Use(connection);

            var seen = 0;
            await foreach (var _ in session.QueryStream<StreamRow>(Ordered(connection)))
            {
                if (++seen == 5)
                    break;
            }

            Assert.Equal(5, seen);
            //A reader still open on the connection would make every one of these throw.
            Assert.Equal(LargeCount, (await session.Table<StreamRow>().Query()).Count);
            Assert.Equal(LargeCount, await Count(connection));
        }

        [Fact]
        public async Task Leaving_early_on_a_large_result_returns_promptly_and_frees_the_connection()
        {
            await using var connection = await OpenFilled(LargeCount);
            var session = fixture.Database.Use(connection);

            var stopwatch = Stopwatch.StartNew();
            await foreach (var _ in session.QueryStream<StreamRow>(Ordered(connection)))
                break;

            //A functional check, not a benchmark: it only has to finish. Abandoning twenty thousand rows
            //takes milliseconds when the command is cancelled, and the connection is usable straight after.
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(30), $"took {stopwatch.Elapsed}");
            Assert.Equal(LargeCount, await Count(connection));
        }

        [Fact]
        public async Task An_exception_in_the_loop_releases_the_reader()
        {
            await using var connection = await OpenFilled(100);
            var session = fixture.Database.Use(connection);

            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            {
                await foreach (var _ in session.QueryStream<StreamRow>(Ordered(connection)))
                    throw new InvalidOperationException("stop");
            });

            Assert.Equal(100, await Count(connection));
        }

        [Fact]
        public async Task Cancelling_in_the_middle_stops_the_stream_and_releases_the_reader()
        {
            await using var connection = await OpenFilled(LargeCount);
            var session = fixture.Database.Use(connection);
            using var cts = new CancellationTokenSource();

            var seen = 0;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            {
                await foreach (var _ in session.QueryStream<StreamRow>(Ordered(connection), null, cts.Token))
                {
                    if (++seen == 10)
                        await cts.CancelAsync();
                }
            });

            Assert.Equal(10, seen);
            Assert.Equal(LargeCount, await Count(connection));
        }

        [Fact]
        public async Task The_token_given_to_the_enumerator_cancels_as_well()
        {
            await using var connection = await OpenFilled(LargeCount);
            var session = fixture.Database.Use(connection);
            using var cts = new CancellationTokenSource();

            var seen = 0;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            {
                await foreach (var _ in session.QueryStream<StreamRow>(Ordered(connection)).WithCancellation(cts.Token))
                {
                    if (++seen == 10)
                        await cts.CancelAsync();
                }
            });

            Assert.Equal(10, seen);
            Assert.Equal(LargeCount, await Count(connection));
        }

        [Fact]
        public async Task A_token_cancelled_before_the_start_reads_nothing()
        {
            await using var connection = await OpenFilled(5);
            var session = fixture.Database.Use(connection);
            using var cts = new CancellationTokenSource();
            await cts.CancelAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            {
                await foreach (var _ in session.QueryStream<StreamRow>(Ordered(connection), null, cts.Token))
                {
                }
            });

            Assert.Equal(5, await Count(connection));
        }

        [Fact]
        public async Task The_generated_reader_streams_the_same_rows_as_the_run_time_one()
        {
            await using var connection = await OpenFilled(50);
            var session = fixture.Database.Use(connection);

            var formatter = fixture.CommandBuilder.DatabaseFormatter;
            Assert.True(DbReaderExtensions.GetRowReader<StreamRow>(TableDescriptorFactory.Create(typeof(StreamRow), formatter)).IsGenerated);
            Assert.False(DbReaderExtensions.GetRowReader<RuntimeStreamRow>(TableDescriptorFactory.Create(typeof(RuntimeStreamRow), formatter)).IsGenerated);

            var generated = new List<StreamRow>();
            await foreach (var row in session.QueryStream<StreamRow>(Ordered(connection)))
                generated.Add(row);
            var runtime = new List<RuntimeStreamRow>();
            await foreach (var row in session.QueryStream<RuntimeStreamRow>(Ordered(connection)))
                runtime.Add(row);

            Assert.Equal(50, generated.Count);
            Assert.Equal(generated.Select(r => (r.Id, r.Position, r.Payload)), runtime.Select(r => (r.Id, r.Position, r.Payload)));
        }

        [Fact]
        [Exercises("IDatabase.QueryStream<T>(String, Object, CancellationToken)")]
        [Exercises("IDatabaseTable`1.QueryStream(CancellationToken)")]
        [Exercises("IDatabaseTable`1.QueryStream(Object, CancellationToken)")]
        public async Task The_database_streams_and_releases_its_connection_when_it_is_done()
        {
            await using var connection = await OpenFilled(LargeCount);
            var database = fixture.CreateDatabase(new DatabaseOptions(), Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
            var sql = Ordered(connection);

            var expected = 0;
            await foreach (var row in database.QueryStream<StreamRow>(sql))
                Assert.Equal(expected++, row.Position);
            Assert.Equal(LargeCount, expected);

            var all = 0;
            await foreach (var _ in database.Table<StreamRow>().QueryStream())
                ++all;
            Assert.Equal(LargeCount, all);

            var byExample = new List<int>();
            await foreach (var row in database.Table<StreamRow>().QueryStream(new { Position = 3 }))
                byExample.Add(row.Position);
            Assert.Equal([3], byExample);

            var filtered = new List<int>();
            var filter = TestSql.Quote(fixture, "SELECT [Id],[Position],[Payload] FROM [StreamRow] WHERE [Position] < @Position ORDER BY [Position]");
            await foreach (var row in database.QueryStream<StreamRow>(filter, new { Position = 3 }))
                filtered.Add(row.Position);
            Assert.Equal([0, 1, 2], filtered);
        }

        [Fact]
        public async Task The_database_gives_its_connections_back_when_the_loop_is_left_early_or_cancelled()
        {
            await using var connection = await OpenFilled(2_000);
            var database = fixture.CreateDatabase(new DatabaseOptions(), Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);

            //Every driver pools a hundred connections by default, and waits for one to come back when
            //they are all out. A stream that kept its connection would hang the loop before the end.
            for (var i = 0; i < AbandonedStreams; ++i)
            {
                await foreach (var _ in database.Table<StreamRow>().QueryStream())
                    break;
            }

            for (var i = 0; i < AbandonedStreams; ++i)
            {
                using var local = new CancellationTokenSource();
                var seen = 0;
                await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                {
                    await foreach (var _ in database.Table<StreamRow>().QueryStream(local.Token))
                    {
                        if (++seen == 2)
                            await local.CancelAsync();
                    }
                });
            }

            Assert.Equal(2_000, await Count(connection));
        }

        [Fact]
        public async Task A_failure_in_the_database_stream_is_logged_and_rethrown_like_any_other_operation()
        {
            var logger = new CapturingLogger();
            var database = fixture.CreateDatabase(new DatabaseOptions { ExceptionLevel = Microsoft.Extensions.Logging.LogLevel.Warning }, logger);

            var ex = await Record.ExceptionAsync(async () =>
            {
                await foreach (var _ in database.QueryStream<StreamRow>("SELECT * FROM a_table_that_is_not_there"))
                {
                }
            });

            Assert.NotNull(ex);
            Assert.IsType(fixture.ServerExceptionType, ex);
            var entry = Assert.Single(logger.Entries, e => e.Level == Microsoft.Extensions.Logging.LogLevel.Warning);
            Assert.Same(ex, entry.Exception);
            Assert.Contains("QueryStream", entry.Message, StringComparison.Ordinal);
        }

        private async Task<int> Count(DbConnection connection)
        {
            var count = 0;
            await foreach (var _ in fixture.Database.Use(connection).Table<StreamRow>().QueryStream())
                ++count;
            return count;
        }


        /// <summary>
        ///     The same table as <see cref="StreamRow"/>, on a type the source generator leaves to the
        ///     run-time reader because it is nested and private.
        /// </summary>
        [Table("StreamRow")]
        private sealed class RuntimeStreamRow
        {
            [Column(Name = "Id", IsKey = true, KeySource = KeySource.Caller, Length = 50, KeyGenerator = typeof(StringKeys))]
            public string Id { get; set; } = string.Empty;

            [Column(Name = "Position")]
            public int Position { get; set; }

            [Column(Name = "Payload", Length = 200)]
            public string Payload { get; set; } = string.Empty;
        }

        private sealed class CapturingLogger : Microsoft.Extensions.Logging.ILogger
        {
            public List<(Microsoft.Extensions.Logging.LogLevel Level, string Message, Exception? Exception)> Entries { get; } = [];

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

            public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => Entries.Add((logLevel, formatter(state, exception), exception));
        }
    }
}
