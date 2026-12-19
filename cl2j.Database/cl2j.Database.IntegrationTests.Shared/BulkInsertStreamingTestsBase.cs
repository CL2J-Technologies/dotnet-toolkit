using System.Data;
using System.Data.Common;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using cl2j.Database.Keys;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     A bulk insert reads its source while it writes: what that must not change (all or nothing, a
    ///     connection left usable, every row written once) and whose timeout it waits with.
    /// </summary>
    public abstract class BulkInsertStreamingTestsBase(IDatabaseFixture fixture) : IAsyncLifetime
    {
        //More than one batch of the multi-row INSERT and more than one packet of every bulk copy, so
        //rows have reached the server when the source fails.
        protected const int RowsBeforeTheFailure = 2500;

        //Enough rows after the cancellation that a provider which ignored it would be seen to.
        private const int RowsOfACancelledSource = 20_000;

        private ServiceProvider provider = null!;
        private IDatabase database = null!;

        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        public async ValueTask InitializeAsync()
        {
            provider = Services(o => o.ConnectionString = fixture.ConnectionString);
            database = provider.GetRequiredService<IDatabase>();

            await database.Table<StreamedRow>().DropTableIfExists(Cancel);
            await database.Table<StreamedRow>().CreateTable(Cancel);
            await database.Table<StreamedNote>().DropTableIfExists(Cancel);
            await database.Table<StreamedNote>().CreateTable(Cancel);
        }

        public async ValueTask DisposeAsync()
        {
            await database.Table<StreamedRow>().DropTableIfExists(CancellationToken.None);
            await database.Table<StreamedNote>().DropTableIfExists(CancellationToken.None);
            await provider.DisposeAsync();
            GC.SuppressFinalize(this);
        }

        private ServiceProvider Services(Action<DatabaseOptions> configure)
        {
            var services = new ServiceCollection();
            fixture.AddDatabase(services, null, configure);
            return services.BuildServiceProvider();
        }

        private static StreamedRow Row(string id) => new() { Id = id, Label = $"label {id}" };

        private async Task<int> Count<T>(DbConnection connection, DbTransaction? transaction = null)
            => (await fixture.Database.Use(connection, transaction).Table<T>().Query((object?)null, Cancel)).Count;

        /// <summary>An open connection of the fixture.</summary>
        protected Task<DbConnection> OpenAsync() => fixture.OpenAsync();

        //Sends a query of the library over the connection being written, part way through.
        private IEnumerable<StreamedRow> QueryingItsConnection(DbConnection connection, DbTransaction? transaction)
        {
            for (var i = 0; i < RowsBeforeTheFailure; ++i)
            {
                if (i == RowsBeforeTheFailure / 2)
                    fixture.Database.Use(connection, transaction).Table<StreamedRow>().Query((object?)null, Cancel).GetAwaiter().GetResult();

                yield return Row($"{i}");
            }
        }

        //Yields its rows, then fails as a source that lost what it reads from does.
        private static IEnumerable<StreamedRow> FailingAfter(int rows)
        {
            for (var i = 0; i < rows; ++i)
                yield return Row($"{i}");

            throw new SourceFailedException();
        }

        //Cancels the token once it has given its rows, and goes on giving others: the provider learns
        //of it in the middle of its write.
        private static IEnumerable<StreamedRow> CancellingAfter(int rows, CancellationTokenSource cancellation)
        {
            for (var i = 0; i < RowsOfACancelledSource; ++i)
            {
                if (i == rows)
                    cancellation.Cancel();

                yield return Row($"{i}");
            }
        }

        /// <summary>
        ///     Bulk inserts from a source that sends a query over the connection being written, part
        ///     way through: what the bulk insert failed with, and the connection's state after it.
        /// </summary>
        protected async Task<(Exception? Failure, ConnectionState State, int Stored)> BulkInsertFromASourceQueryingItsConnection(bool inACallersTransaction)
        {
            await using var connection = await fixture.OpenAsync();
            await using var transaction = inACallersTransaction ? await connection.BeginTransactionAsync(Cancel) : null;

            IEnumerable<StreamedRow> Source()
            {
                for (var i = 0; i < RowsBeforeTheFailure; ++i)
                {
                    if (i == RowsBeforeTheFailure / 2)
                    {
                        using var command = connection.CreateCommand();
                        command.Transaction = transaction;
                        command.CommandText = "SELECT 1";
                        command.ExecuteScalar();
                    }

                    yield return Row($"{i}");
                }
            }

            var failure = await Record.ExceptionAsync(() => fixture.Database.Use(connection, transaction).Table<StreamedRow>().BulkInsert(Source(), Cancel));
            var state = connection.State;
            var stored = failure is null ? await Count<StreamedRow>(connection, transaction) : 0;

            if (transaction is not null)
                await transaction.RollbackAsync(Cancel);

            return (failure, state, stored);
        }

        private static async Task AssertFailedByTheSource(Func<Task> bulkInsert)
        {
            var failure = await Record.ExceptionAsync(bulkInsert);

            Assert.NotNull(failure);
            Assert.IsType<SourceFailedException>(failure);
        }

        [Fact]
        [Exercises("IDatabaseTable`1.BulkInsert(IEnumerable`1, CancellationToken)")]
        public async Task A_bulk_insert_of_a_use_session_waits_with_the_timeout_of_the_database_of_the_session()
        {
            await using var impatient = Services(o =>
            {
                o.ConnectionString = fixture.ConnectionString;
                o.BulkInsertTimeout = TimeSpan.FromSeconds(1);
            });

            //An uncommitted row: a second row of the same key waits for the transaction that holds it.
            await using var holder = await database.BeginTransaction(cancellationToken: Cancel);
            await holder.Table<StreamedRow>().Insert(Row("held"), Cancel);

            //A connection no database opened: asked for its own configuration it answers with the
            //static one, whose timeout is the connection timeout, far longer than a second.
            await using var connection = await fixture.OpenAsync();
            await using var session = impatient.GetRequiredService<IDatabase>().Use(connection);

            //On another thread: a driver may wait for the server inside the call, before it hands a
            //task back, and the wait would not be seen.
            var bulkInsert = Task.Run(() => session.Table<StreamedRow>().BulkInsert([Row("held")], Cancel), Cancel);
            var first = await Task.WhenAny(bulkInsert, Task.Delay(TimeSpan.FromSeconds(8), Cancel));

            //Rolls the holder back: a bulk insert still waiting goes through, rather than hang the test.
            await holder.DisposeAsync();
            var failure = await Record.ExceptionAsync(() => bulkInsert);

            Assert.True(first == bulkInsert, "The bulk insert was still waiting after 8 seconds: it did not use the 1 second timeout of the database of its session.");
            Assert.NotNull(failure);
            Assert.Contains("imeout", failure.ToString(), StringComparison.Ordinal);
        }

        [Fact]
        public async Task A_source_that_fails_part_way_writes_nothing_and_leaves_the_connection_usable()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            await AssertFailedByTheSource(() => session.Table<StreamedRow>().BulkInsert(FailingAfter(RowsBeforeTheFailure), Cancel));

            Assert.Equal(0, await Count<StreamedRow>(connection));
            await session.Table<StreamedRow>().BulkInsert([Row("after")], Cancel);
            Assert.Equal(1, await Count<StreamedRow>(connection));
        }

        [Fact]
        public async Task A_source_that_fails_part_way_in_a_transaction_of_the_caller_is_undone_by_its_rollback()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            await using (var transaction = await connection.BeginTransactionAsync(Cancel))
            {
                await AssertFailedByTheSource(() => fixture.Database.Use(connection, transaction).Table<StreamedRow>().BulkInsert(FailingAfter(RowsBeforeTheFailure), Cancel));
                await transaction.RollbackAsync(Cancel);
            }

            Assert.Equal(0, await Count<StreamedRow>(connection));
            await session.Table<StreamedRow>().BulkInsert([Row("after")], Cancel);
            Assert.Equal(1, await Count<StreamedRow>(connection));
        }

        [Fact]
        public async Task A_source_that_fails_after_rows_the_server_would_refuse_is_still_the_failure_reported()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            //Two rows of one key: the server refuses them, when it is given them before the failure.
            static IEnumerable<StreamedRow> Source()
            {
                yield return Row("twice");
                yield return Row("twice");

                throw new SourceFailedException();
            }

            await AssertFailedByTheSource(() => session.Table<StreamedRow>().BulkInsert(Source(), Cancel));

            Assert.Equal(0, await Count<StreamedRow>(connection));
            await session.Table<StreamedRow>().BulkInsert([Row("after")], Cancel);
            Assert.Equal(1, await Count<StreamedRow>(connection));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task A_source_that_uses_the_library_on_its_connection_is_refused_and_leaves_it_usable(bool inACallersTransaction)
        {
            //Disposed by hand, once the bulk insert is known to be over: see the limit below.
            var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var transaction = inACallersTransaction ? await connection.BeginTransactionAsync(Cancel) : null;

            //With a limit: a query sent to SQL Server from the middle of a bulk copy is never answered,
            //so that without the refusal this fails rather than hangs.
            var bulkInsert = Task.Run(() => fixture.Database.Use(connection, transaction).Table<StreamedRow>().BulkInsert(QueryingItsConnection(connection, transaction), Cancel), Cancel);
            var first = await Task.WhenAny(bulkInsert, Task.Delay(TimeSpan.FromSeconds(30), Cancel));
            Assert.True(first == bulkInsert, "The bulk insert did not come back: the query of its source was sent on the connection being written.");

            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => bulkInsert);
            Assert.Contains("A bulk insert is writing on this connection", failure.Message, StringComparison.Ordinal);
            Assert.Equal(ConnectionState.Open, connection.State);

            if (transaction is not null)
            {
                await transaction.RollbackAsync(Cancel);
                await transaction.DisposeAsync();
            }

            Assert.Equal(0, await Count<StreamedRow>(connection));
            await session.Table<StreamedRow>().BulkInsert([Row("after")], Cancel);
            Assert.Equal(1, await Count<StreamedRow>(connection));
            await connection.DisposeAsync();
        }

        [Fact]
        public async Task A_bulk_insert_cancelled_during_its_write_is_cancelled_and_leaves_the_connection_open()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Cancel);

            var given = 0;

            var failure = await Record.ExceptionAsync(
                () => session.Table<StreamedRow>().BulkInsert(CancellingAfter(RowsBeforeTheFailure, cancellation).Select(row => { ++given; return row; }), cancellation.Token));

            Assert.IsAssignableFrom<OperationCanceledException>(failure);
            Assert.Equal(ConnectionState.Open, connection.State);
            //The source is left where the cancellation found it, however long it is.
            Assert.Equal(RowsBeforeTheFailure + 1, given);
            Assert.Equal(0, await Count<StreamedRow>(connection));
        }

        [Fact]
        public async Task A_bulk_insert_cancelled_in_a_transaction_of_the_caller_is_undone_by_its_rollback()
        {
            await using var connection = await fixture.OpenAsync();
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Cancel);

            await using (var transaction = await connection.BeginTransactionAsync(Cancel))
            {
                var failure = await Record.ExceptionAsync(
                    () => fixture.Database.Use(connection, transaction).Table<StreamedRow>().BulkInsert(CancellingAfter(RowsBeforeTheFailure, cancellation), cancellation.Token));

                Assert.IsAssignableFrom<OperationCanceledException>(failure);
                Assert.Equal(ConnectionState.Open, connection.State);
                await transaction.RollbackAsync(Cancel);
            }

            Assert.Equal(0, await Count<StreamedRow>(connection));
        }

        [Fact]
        public async Task A_lazy_source_is_read_once_and_every_row_written_keeps_the_key_it_was_given()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var produced = new List<StreamedNote>();

            IEnumerable<StreamedNote> Source()
            {
                for (var i = 0; i < RowsBeforeTheFailure; ++i)
                {
                    var note = new StreamedNote { Position = i };
                    produced.Add(note);
                    yield return note;
                }
            }

            await session.Table<StreamedNote>().BulkInsert(Source(), Cancel);

            var written = await session.Table<StreamedNote>().Query((object?)null, Cancel);
            Assert.Equal(RowsBeforeTheFailure, produced.Count);
            Assert.Equal(
                produced.Select(note => (note.Id, note.Position)).Order(),
                written.Select(note => (note.Id, note.Position)).Order());
            Assert.All(produced, note => Assert.NotEmpty(note.Id));
        }

        private sealed class SourceFailedException : Exception;
    }

    /// <summary>A row whose key the caller supplies.</summary>
    [Table("StreamedRows")]
    public sealed class StreamedRow
    {
        [Column(Name = "Id", IsKey = true, KeySource = KeySource.Caller, Length = 50, KeyGenerator = typeof(StringKeys))]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "Label", Length = 50)]
        public string Label { get; set; } = string.Empty;
    }

    /// <summary>A row whose key the library generates.</summary>
    [Table("StreamedNotes")]
    public sealed class StreamedNote
    {
        [Column(Name = "Id", IsKey = true, Length = 50, KeyGenerator = typeof(StringKeys))]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "Position")]
        public int Position { get; set; }
    }
}
