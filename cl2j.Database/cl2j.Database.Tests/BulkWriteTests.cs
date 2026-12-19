using System.Collections;
using System.Data.Common;
using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     What a bulk insert hands its provider: the rows read from the caller's items as the
    ///     provider asks for them, and the timeout of whoever runs the operation.
    /// </summary>
    public class BulkWriteTests
    {
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        /// <summary>A provider whose bulk write is what the test says.</summary>
        private sealed class Writing(Func<BulkWrite, CancellationToken, Task>? write = null) : TestProviderCommandBuilder
        {
            public BulkWrite? Last { get; private set; }

            protected override Task WriteBulkAsync(BulkWrite bulk, CancellationToken cancellationToken)
            {
                Last = bulk;
                return write?.Invoke(bulk, cancellationToken) ?? Task.CompletedTask;
            }
        }

        private sealed class Note
        {
            [Column(IsKey = true, Length = 50, KeyGenerator = typeof(StringKeys))]
            public string Id { get; set; } = string.Empty;

            public int Position { get; set; }
        }

        //Counts what it gives, so that a test can say how far it was read.
        private sealed class Source<T>(int count, Func<int, T> item, int failingAt = -1) : IEnumerable<T>
        {
            public List<T> Given { get; } = [];
            public int Passes { get; private set; }
            public int Released { get; private set; }

            public IEnumerator<T> GetEnumerator()
            {
                ++Passes;
                return Items();
            }

            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

            private IEnumerator<T> Items()
            {
                try
                {
                    for (var i = 0; i < count; ++i)
                    {
                        if (i == failingAt)
                            throw new InvalidDataException("The source failed.");

                        var next = item(i);
                        Given.Add(next);
                        yield return next;
                    }
                }
                finally
                {
                    ++Released;
                }
            }
        }

        private static Source<Parcel> Parcels(int count = 100, int failingAt = -1) => new(count, i => new Parcel { Id = i }, failingAt);

        private static Source<Note> Notes(int count = 100) => new(count, i => new Note { Position = i });

        private static DatabaseOptions Timeout(int seconds) => new() { BulkInsertTimeout = TimeSpan.FromSeconds(seconds) };

        private static Writing ReadingOne(List<int> positions)
            => new(async (bulk, token) =>
            {
                Assert.True(await bulk.Rows.ReadAsync(token));
                positions.Add((int)bulk.Rows["Position"]);
            });

        private static Func<BulkWrite, CancellationToken, Task> ReadingEverything => async (bulk, token) =>
        {
            while (await bulk.Rows.ReadAsync(token))
            {
            }
        };

        [Fact]
        public async Task A_provider_that_reads_one_row_has_made_the_source_give_one_item()
        {
            var source = Parcels();
            var givenAtTheFirstRow = 0;
            var builder = new Writing(async (bulk, token) =>
            {
                await bulk.Rows.ReadAsync(token);
                givenAtTheFirstRow = source.Given.Count;
            });

            await new RecordingDatabase(builder).Table<Parcel>().BulkInsert(source, Token);

            Assert.Equal(1, givenAtTheFirstRow);
            Assert.Single(source.Given);
            Assert.Equal(1, source.Passes);
        }

        [Fact]
        public async Task A_session_over_a_connection_reads_no_further_than_the_provider_does()
        {
            var source = Parcels();
            var builder = new Writing((bulk, token) => bulk.Rows.ReadAsync(token));
            var database = new RecordingDatabase(builder);

            await database.Use(database.Open()).Table<Parcel>().BulkInsert(source, Token);

            Assert.Single(source.Given);
        }

        [Fact]
        public async Task A_generated_key_is_set_on_each_item_as_its_row_is_read()
        {
            var source = Notes();
            List<int> positions = [];

            await new RecordingDatabase(ReadingOne(positions)).Table<Note>().BulkInsert(source, Token);

            Assert.Equal([0], positions);
            Assert.NotEmpty(Assert.Single(source.Given).Id);
        }

        [Fact]
        public async Task A_direct_bulk_insert_of_the_builder_generates_no_key()
        {
            var source = Notes(1);
            var builder = new Writing(ReadingEverything);

            await builder.BulkInsert(new RecordingDbConnection(), source, new DatabaseOptions(), Token);

            Assert.Empty(Assert.Single(source.Given).Id);
        }

        //Takes the bulk insert over by implementing the interface again, and keeps what it is handed.
        private sealed class Keeping : TestProviderCommandBuilder, ICommandBuilder
        {
            public object? Received { get; private set; }

            public new Task BulkInsert<TIn>(DbConnection connection, IEnumerable<TIn> items, DatabaseOptions options, CancellationToken cancellationToken, DbTransaction? transaction = null)
            {
                Received = items;
                return Task.CompletedTask;
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task A_builder_with_a_bulk_insert_of_its_own_is_handed_the_items_with_their_keys(bool throughAView)
        {
            var source = Notes(3);
            var builder = new Keeping();
            var database = new RecordingDatabase(builder);

            if (throughAView)
                await database.Table<Note>().BulkInsert(source, Token);
            else
                await database.Use(database.Open()).Table<Note>().BulkInsert(source, Token);

            var received = Assert.IsType<IReadOnlyCollection<Note>>(builder.Received, exactMatch: false);
            Assert.Equal(source.Given, received);
            Assert.All(received, note => Assert.NotEmpty(note.Id));
            Assert.Equal(1, source.Passes);
        }

        [Fact]
        public async Task A_builder_that_derives_from_nothing_of_the_library_is_called_through_the_interface()
        {
            var writing = new Writing(ReadingEverything);
            var source = Notes(3);
            var database = new RecordingDatabase(ForeignCommandBuilder.Around(writing), Timeout(77));

            await database.Table<Note>().BulkInsert(source, Token);

            Assert.All(source.Given, note => Assert.NotEmpty(note.Id));
            //The interface carries the options of the database: its bulk insert timeout reaches the builder.
            Assert.Equal(77, writing.Last!.TimeoutSeconds);
        }

        [Fact]
        public async Task The_provider_is_given_what_it_writes_with()
        {
            var builder = new Writing();
            var database = new RecordingDatabase(builder);
            var connection = database.Open();
            var transaction = new RecordingTransaction(connection);

            await database.Use(connection, transaction).Table<Parcel>().BulkInsert([new Parcel()], Token);

            var bulk = builder.Last!;
            Assert.Same(connection, bulk.Connection);
            Assert.Same(transaction, bulk.Transaction);
            Assert.Equal("`sales`.`Parcels`", bulk.Table.NameFormatted);
            Assert.Equal(["Label"], bulk.Columns.Select(c => c.Name));
            Assert.Equal(1, bulk.Rows.FieldCount);
            Assert.Equal("Label", bulk.Rows.GetName(0));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("Archive")]
        public async Task A_session_over_a_connection_of_another_database_gives_the_timeout_of_its_own(string? table)
        {
            var builder = new Writing();
            var connection = new RecordingDatabase(new TestProviderCommandBuilder(), Timeout(5)).Open();
            await using var session = new RecordingDatabase(builder, Timeout(77)).Use(connection);
            var view = table is null ? session.Table<Parcel>() : session.Table<Parcel>(table);

            await view.BulkInsert([new Parcel()], Token);

            Assert.Equal(77, builder.Last!.TimeoutSeconds);
        }

        [Fact]
        public async Task A_session_gives_the_timeout_of_its_database()
        {
            var builder = new Writing();

            var database = new RecordingDatabase(builder, Timeout(77));
            await database.Use(database.Open()).Table<Parcel>().BulkInsert([new Parcel()], Token);

            Assert.Equal(77, builder.Last!.TimeoutSeconds);
        }

        [Fact]
        public async Task A_direct_bulk_insert_of_the_builder_takes_the_timeout_of_the_options_it_is_given()
        {
            var builder = new Writing();
            var connection = new RecordingDatabase(new TestProviderCommandBuilder()).Open();

            await builder.BulkInsert(connection, [new Parcel()], Timeout(5), Token);

            Assert.Equal(5, builder.Last!.TimeoutSeconds);
        }

        [Fact]
        public async Task A_direct_bulk_insert_of_the_builder_with_a_short_timeout_rounds_it_up()
        {
            var builder = new Writing();
            var options = new DatabaseOptions { BulkInsertTimeout = TimeSpan.FromMilliseconds(500) };

            await builder.BulkInsert(new RecordingDbConnection(), [new Parcel()], options, Token);

            Assert.Equal(1, builder.Last!.TimeoutSeconds);
        }

        [Fact]
        public async Task A_direct_bulk_insert_of_the_builder_without_options_is_refused()
        {
            var builder = new Writing();

            var thrown = await Assert.ThrowsAsync<ArgumentNullException>(() => builder.BulkInsert(new RecordingDbConnection(), [new Parcel()], null!, Token));

            Assert.Equal("options", thrown.ParamName);
            Assert.Null(builder.Last);
        }

        [Fact]
        public async Task Without_a_bulk_insert_timeout_the_connection_timeout_is_given()
        {
            var builder = new Writing();
            var database = new RecordingDatabase(builder);
            var connection = database.Open();

            await database.Use(connection).Table<Parcel>().BulkInsert([new Parcel()], Token);

            Assert.Equal(connection.ConnectionTimeout, builder.Last!.TimeoutSeconds);
        }

        [Fact]
        public async Task The_source_is_released_and_the_rows_closed_once_the_write_is_over()
        {
            var source = Parcels();
            var builder = new Writing((bulk, token) => bulk.Rows.ReadAsync(token));

            await new RecordingDatabase(builder).Table<Parcel>().BulkInsert(source, Token);

            Assert.Equal(1, source.Released);
            Assert.True(builder.Last!.Rows.IsClosed);
        }

        [Fact]
        public async Task A_source_that_fails_fails_the_bulk_insert_with_its_own_exception()
        {
            var source = Parcels(failingAt: 2);
            var builder = new Writing(ReadingEverything);
            var database = new RecordingDatabase(builder);

            var failure = await Assert.ThrowsAsync<InvalidDataException>(() => database.Table<Parcel>().BulkInsert(source, Token));

            Assert.Equal("The source failed.", failure.Message);
            Assert.Equal(2, source.Given.Count);
            Assert.Equal(1, source.Released);
            Assert.True(builder.Last!.Rows.IsClosed);
        }

        [Fact]
        public async Task No_source_is_refused_before_the_provider_is_called()
        {
            var builder = new Writing();
            var database = new RecordingDatabase(builder);

            await Assert.ThrowsAsync<ArgumentNullException>(() => database.Use(database.Open()).Table<Parcel>().BulkInsert(null!, Token));
            await Assert.ThrowsAsync<ArgumentNullException>(() => database.Use(database.Open()).Table<Note>().BulkInsert(null!, Token));
            await Assert.ThrowsAsync<ArgumentNullException>(() => builder.BulkInsert<Parcel>(database.Open(), null!, new DatabaseOptions(), Token));

            Assert.Null(builder.Last);
        }
    }
}
