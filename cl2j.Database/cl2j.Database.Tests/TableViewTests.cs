using System.Data;
using System.Data.Common;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
using cl2j.Database.Domain;
using Microsoft.Extensions.Logging;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     A <see cref="DatabaseTable{T}"/> runs every operation of the library that names a table
    ///     against the table it was given. See issue #152.
    /// </summary>
    public class TableViewTests
    {
        private static readonly Dictionary<string, Func<DatabaseTable<Parcel>, CancellationToken, Task>> Operations = new()
        {
            ["TableExists"] = (view, token) => view.TableExists(token),
            ["CreateTable"] = (view, token) => view.CreateTable(token),
            ["CreateTableIfRequired"] = (view, token) => view.CreateTableIfRequired(token),
            ["DropTable"] = (view, token) => view.DropTable(token),
            ["DropTableIfExists"] = (view, token) => view.DropTableIfExists(token),
            ["Insert"] = (view, token) => view.Insert(NewParcel(), token),
            ["InsertReturning"] = (view, token) => view.Insert<long>(NewParcel(), token),
            ["Update"] = (view, token) => view.Update(NewParcel(), token),
            ["UpdateColumn"] = (view, token) => view.UpdateColumn(NewParcel(), "Label", "other", token),
            ["Delete"] = (view, token) => view.Delete(NewParcel(), token),
            ["DeleteKey"] = (view, token) => view.DeleteKey(3, token),
            ["Query"] = (view, token) => view.Query(token),
            ["QueryFiltered"] = (view, token) => view.Query(new { Label = "a" }, token),
            ["QueryStream"] = (view, token) => Drain(view.QueryStream(token)),
            ["QueryStreamFiltered"] = (view, token) => Drain(view.QueryStream(new { Label = "a" }, token)),
            ["QuerySingle"] = (view, token) => view.QuerySingle(new { Label = "a" }, token),
            ["QueryKey"] = (view, token) => view.QueryKey(3, token),
            ["QueryKeys"] = (view, token) => view.QueryKeys([1, 2, 3, 4], token),
            ["Exists"] = (view, token) => view.Exists(new { Label = "a" }, token),
            ["BuildSelectStatement"] = async (view, token) => await view.BuildSelectStatement("WHERE 1=1", token),
        };

        //What runs no command of its own.
        private static readonly string[] WithoutCommand = ["BuildSelectStatement"];

        public static TheoryData<string> OperationNames => [.. Operations.Keys];

        public static TheoryData<string> CommandOperationNames => [.. Operations.Keys.Except(WithoutCommand)];

        private static Parcel NewParcel() => new() { Id = 3, Label = "a" };

        private static async Task Drain<T>(IAsyncEnumerable<T> rows)
        {
            await foreach (var _ in rows)
            {
            }
        }

        //A table that is not there, for the operation that only creates a missing one; one that is,
        //for every other.
        private static RecordingDatabase Database(string operation, ICommandBuilder? commandBuilder = null)
            => new(commandBuilder ?? new TestProviderCommandBuilder())
            {
                Configure = connection => connection.ScalarResult = operation == "CreateTableIfRequired" ? null : 1
            };

        private static async Task<string> Run(string operation, DatabaseTable<Parcel> view)
        {
            var token = TestContext.Current.CancellationToken;
            if (operation == "BuildSelectStatement")
                return await view.BuildSelectStatement("WHERE 1=1", token);

            await Operations[operation](view, token);
            return string.Empty;
        }

        //Everything an operation sent: the text of each command and the values bound to it.
        private static List<string> Sent(RecordingDatabase database)
            => [.. database.Connections.SelectMany(c => c.Commands).Select(command
                => command.CommandText + " | " + string.Join(",", command.Parameters.Cast<DbParameter>().Select(p => $"{p.ParameterName}={p.Value}")))];

        private static async Task<List<string>> Trace(string operation, TestProviderCommandBuilder builder, Func<RecordingDbConnection, DatabaseTable<Parcel>> view)
        {
            var database = Database(operation, builder);
            var connection = database.Open();
            var text = await Run(operation, view(connection));

            List<string> sent = [.. Sent(database), text];
            if (builder.LastBulk is { } bulk)
                sent.Add(bulk.Table.NameFormatted);
            return sent;
        }

        [Theory]
        [MemberData(nameof(OperationNames))]
        public async Task A_view_with_a_schema_does_to_its_table_what_the_default_view_does_to_the_default_one(string operation)
        {
            var original = await Trace(operation, new TestProviderCommandBuilder(), c => c.Table<Parcel>());
            var moved = await Trace(operation, new TestProviderCommandBuilder(), c => c.Table<Parcel>("Archive", "old"));

            Assert.Equal(original.Select(line => line
                    .Replace("`sales`.`Parcels`", "`old`.`Archive`", StringComparison.Ordinal)
                    .Replace("=Parcels", "=Archive", StringComparison.Ordinal)
                    .Replace("=sales", "=old", StringComparison.Ordinal)), moved);
            Assert.Contains(moved, line => line.Contains("Archive", StringComparison.Ordinal));
        }

        [Theory]
        [MemberData(nameof(OperationNames))]
        public async Task A_view_without_a_schema_inherits_none(string operation)
        {
            var moved = await Trace(operation, new TestProviderCommandBuilder(), c => c.Table<Parcel>("Archive"));

            Assert.Contains(moved, line => line.Contains("Archive", StringComparison.Ordinal));
            Assert.DoesNotContain(moved, line => line.Contains("sales", StringComparison.Ordinal));
            Assert.DoesNotContain(moved, line => line.Contains("Parcels", StringComparison.Ordinal));
        }

        [Fact]
        public async Task Without_a_schema_the_server_is_asked_about_its_current_one()
        {
            var database = Database("TableExists");

            await database.Table<Parcel>("Archive").TableExists(TestContext.Current.CancellationToken);

            Assert.Contains("SCHEMA()", Sent(database)[0], StringComparison.Ordinal);
        }

        [Fact]
        public async Task A_bulk_insert_through_a_view_fills_its_table()
        {
            var builder = new TestProviderCommandBuilder();
            var connection = new RecordingDatabase(builder).Open();

            await connection.Table<Parcel>("Archive", "old").BulkInsert([NewParcel()], TestContext.Current.CancellationToken);

            Assert.Equal("`old`.`Archive`", builder.LastBulk!.Table.NameFormatted);
            Assert.Equal("Archive", builder.LastBulk.Table.Name);
            Assert.Equal(1, builder.LastBulk.Rows.Rows.Count);
        }

        [Theory]
        [MemberData(nameof(CommandOperationNames))]
        public async Task Every_operation_of_a_connection_view_runs_in_its_transaction(string operation)
        {
            foreach (var named in new[] { false, true })
            {
                var database = Database(operation);
                var connection = database.Open();
                await using var transaction = new RecordingTransaction(connection);
                var view = named ? connection.Table<Parcel>("Archive", transaction: transaction) : connection.Table<Parcel>(transaction);

                await Run(operation, view);

                Assert.NotEmpty(connection.Commands);
                Assert.All(connection.Commands, command => Assert.Same(transaction, command.Transaction));
                Assert.False(connection.WasDisposed);
            }
        }

        [Fact]
        public async Task A_bulk_insert_runs_in_the_transaction_of_the_view()
        {
            var builder = new TestProviderCommandBuilder();
            var connection = new RecordingDatabase(builder).Open();
            await using var transaction = new RecordingTransaction(connection);

            await connection.Table<Parcel>("Archive", transaction: transaction).BulkInsert([NewParcel()], TestContext.Current.CancellationToken);

            Assert.Same(transaction, builder.LastBulk!.Transaction);
        }

        [Theory]
        [MemberData(nameof(CommandOperationNames))]
        public async Task A_database_view_opens_a_connection_for_each_operation_and_closes_it(string operation)
        {
            foreach (var named in new[] { false, true })
            {
                var database = Database(operation);
                var view = named ? database.Table<Parcel>("Archive") : database.Table<Parcel>();

                await Run(operation, view);
                await Run(operation, view);

                Assert.Equal(2, database.Connections.Count);
                Assert.All(database.Connections, c => Assert.True(c.WasDisposed));
                Assert.All(database.Connections.SelectMany(c => c.Commands), command => Assert.Null(command.Transaction));
            }
        }

        [Fact]
        public async Task A_database_view_logs_a_failure_as_the_database_does()
        {
            var logger = new CountingLogger();
            var database = new RecordingDatabase(new TestProviderCommandBuilder(), new DatabaseOptions { ExceptionLevel = LogLevel.Critical }, logger)
            {
                Configure = c => c.ParameterFactory = () => throw new InvalidOperationException("no parameter")
            };
            var token = TestContext.Current.CancellationToken;

            await Assert.ThrowsAsync<InvalidOperationException>(() => database.Table<Parcel>("Archive").Exists(new { Label = "a" }, token));
            await Assert.ThrowsAsync<InvalidOperationException>(() => Drain(database.Table<Parcel>("Archive").QueryStream(new { Label = "a" }, token)));

            Assert.Equal(2, logger.Levels.Count(l => l == LogLevel.Critical));
            Assert.All(database.Connections, c => Assert.True(c.WasDisposed));
        }

        [Fact]
        public async Task A_cancelled_token_stops_a_database_view_before_it_opens_a_connection()
        {
            var database = Database("Query");
            using var cancelled = new CancellationTokenSource();
            await cancelled.CancelAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => database.Table<Parcel>().Query(cancelled.Token));

            Assert.Empty(database.Connections);
        }

        [Fact]
        public async Task A_cancellation_token_is_never_taken_for_a_filter()
        {
            var database = Database("Query");
            var view = database.Table<Parcel>();
            var token = TestContext.Current.CancellationToken;

            //The overloads that take a token alone win over the ones that take a filter. Calling them
            //without the token of the test is what is being checked.
#pragma warning disable xUnit1051
            await view.Query(token);
            await view.Query(default);
            await view.Query();
            await view.Query(null);
            await Drain(view.QueryStream(token));
            await Drain(view.QueryStream());
#pragma warning restore xUnit1051

            Assert.Equal(6, database.Connections.Count);
            Assert.All(database.Connections.SelectMany(c => c.Commands), command => Assert.Empty(command.Parameters.Cast<DbParameter>()));

            object boxed = token;
            await Assert.ThrowsAsync<ArgumentException>("filter", () => view.Query(boxed, token));
            await Assert.ThrowsAsync<ArgumentException>("filter", () => view.QuerySingle(token, token));
            await Assert.ThrowsAsync<ArgumentException>("filter", () => view.Exists(token, token));
            Assert.Throws<ArgumentException>("filter", () => view.QueryStream(boxed, token));
        }

        [Fact]
        public async Task A_filter_is_required_where_one_row_is_asked_for()
        {
            var view = Database("Query").Table<Parcel>();
            var token = TestContext.Current.CancellationToken;

            await Assert.ThrowsAsync<ArgumentNullException>("filter", () => view.QuerySingle(null!, token));
            await Assert.ThrowsAsync<ArgumentNullException>("filter", () => view.Exists(null!, token));
        }

        [Theory]
        [InlineData(null, null, "name")]
        [InlineData("", null, "name")]
        [InlineData("   ", null, "name")]
        [InlineData("Archive", "", "schema")]
        [InlineData("Archive", " ", "schema")]
        public void A_blank_name_or_schema_is_refused(string? name, string? schema, string parameter)
        {
            var database = Database("Query");

            Assert.ThrowsAny<ArgumentException>(() => database.Table<Parcel>(name!, schema)).AssertParameter(parameter);
            Assert.ThrowsAny<ArgumentException>(() => database.Open().Table<Parcel>(name!, schema)).AssertParameter(parameter);
        }

        [Fact]
        public void A_view_needs_a_connection_or_a_database()
        {
            Assert.Throws<ArgumentNullException>(() => ((DbConnection)null!).Table<Parcel>());
            Assert.Throws<ArgumentNullException>(() => ((DbConnection)null!).Table<Parcel>("Archive"));
            Assert.Throws<ArgumentNullException>(() => ((IDatabase)null!).Table<Parcel>());
            Assert.Throws<ArgumentNullException>(() => ((IDatabase)null!).Table<Parcel>("Archive"));
        }

        [Fact]
        public async Task A_dot_is_part_of_the_name()
        {
            var statement = await Database("Query").Table<Parcel>("a.b").BuildSelectStatement(cancellationToken: TestContext.Current.CancellationToken);

            Assert.Contains("FROM `a.b`", statement, StringComparison.Ordinal);
        }

        [Fact]
        public async Task A_view_keeps_the_statements_it_builds()
        {
            var database = Database("Query");
            var view = database.Table<Parcel>("Archive");
            var token = TestContext.Current.CancellationToken;

            await view.Query(token);
            await view.Query(token);
            await view.Query(new { Label = "a" }, token);
            await view.Query(new { Label = "b" }, token);
            await view.UpdateColumn(NewParcel(), "Label", "a", token);
            await view.UpdateColumn(NewParcel(), "Label", "b", token);

            var texts = database.Connections.Select(c => c.Commands[0].CommandText).ToList();
            Assert.Same(texts[0], texts[1]);
            Assert.Same(texts[2], texts[3]);
            Assert.Same(texts[4], texts[5]);
        }

        [Fact]
        public async Task A_database_view_follows_the_command_builder_of_each_connection()
        {
            var first = new RecordingDatabase(new TestProviderCommandBuilder());
            var second = new RecordingDatabase(new TestProviderCommandBuilder("other"));
            var token = TestContext.Current.CancellationToken;
            var view = new SwitchingDatabase(first, second).Table<Parcel>("Archive");

            await view.TableExists(token);
            await view.TableExists(token);

            Assert.DoesNotContain("=other", Sent(first)[0], StringComparison.Ordinal);
            Assert.Contains("=other", Sent(second)[0], StringComparison.Ordinal);
        }

        [Fact]
        public async Task Handlers_work_through_a_view()
        {
            var database = new RecordingDatabase(TypeHandlerHarness.SqlServer()) { Configure = c => c.ScalarResult = 7 };
            var contact = new Contact { Email = new Email("a@b.c") };

            var key = await database.Table<Contact>("Prospects").Insert<OrderId>(contact, TestContext.Current.CancellationToken);

            Assert.Equal(new OrderId(7), key);
            Assert.Equal(new OrderId(7), contact.Id);
            Assert.Contains("INSERT INTO [Prospects]", Sent(database)[0], StringComparison.Ordinal);
            Assert.Contains("Email=a@b.c", Sent(database)[0], StringComparison.Ordinal);
        }

        //A name that only exists at run time must leave nothing behind: neither a descriptor nor a
        //row reader. Contact has handlers, the case where readers are cached per descriptor.
        [Fact]
        public async Task Table_names_used_at_run_time_enter_no_process_wide_cache()
        {
            using var shape = ContactRow();
            var database = new RecordingDatabase(TypeHandlerHarness.SqlServer()) { Configure = c => c.ReaderShape = shape };
            var token = TestContext.Current.CancellationToken;

            await UseContacts(database, "Contacts_warm_up", token);
            var before = CacheSizes();

            for (var i = 0; i < 200; ++i)
                await UseContacts(database, $"Contacts_{i}", token);

            Assert.Equal(before, CacheSizes());
        }

        private static async Task UseContacts(RecordingDatabase database, string name, CancellationToken token)
        {
            var view = database.Table<Contact>(name, "runtime");

            Assert.Equal(new Email("a@b.c"), (await view.Query(token)).Single().Email);
            Assert.NotNull(await view.QueryKey(new OrderId(1), token));
            Assert.Single(await view.QueryKeys([new OrderId(1)], token));
            Assert.True(await view.Exists(new { Priority = Priority.Low }, token));
            await Drain(view.QueryStream(token));
            await view.CreateTable(token);
            await view.Insert(new Contact { Email = new Email("a@b.c") }, token);
        }

        private static List<int> CacheSizes()
            =>
            [
                CacheSize(typeof(Descriptors.TableDescriptorFactory), "TableDescriptors"),
                CacheSize(typeof(Helpers.DbReaderExtensions), "RowReaders"),
                CacheSize(typeof(Helpers.DbReaderExtensions), "HandledRowReaders"),
            ];

        private static int CacheSize(Type owner, string field)
        {
            var cache = owner.GetField(field, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
            return ((System.Collections.ICollection)cache).Count;
        }

        private static DataTable ContactRow()
        {
            var table = new DataTable();
            table.Columns.Add("Id", typeof(int));
            table.Columns.Add("Email", typeof(string));
            table.Columns.Add("Backup", typeof(string));
            table.Columns.Add("Total", typeof(decimal));
            table.Columns.Add("Discount", typeof(decimal));
            table.Columns.Add("Priority", typeof(string));
            table.Columns.Add("Previous", typeof(string));
            table.Columns.Add("Parent", typeof(int));
            table.Rows.Add(1, "a@b.c", DBNull.Value, 1m, DBNull.Value, "Low", DBNull.Value, DBNull.Value);
            return table;
        }

        private sealed class CountingLogger : ILogger
        {
            public List<LogLevel> Levels { get; } = [];

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => Levels.Add(logLevel);
        }

        //Hands out the connections of one database, then of another.
        private sealed class SwitchingDatabase(params RecordingDatabase[] databases)
            : Databases.BaseDatabase(new DatabaseOptions(), Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance)
        {
            private int calls;

            public override Task<DbConnection> CreateConnection() => databases[calls++].CreateConnection();
        }
    }

    internal static class TableViewTestExtensions
    {
        public static void AssertParameter(this ArgumentException exception, string parameter)
            => Assert.Equal(parameter, exception.ParamName);
    }
}
