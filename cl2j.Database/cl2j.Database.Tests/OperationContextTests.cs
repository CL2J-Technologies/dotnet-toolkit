using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     Operations take their command builder from their caller. A database that carries one hands
    ///     it to every operation, its own and those of its table views, which never look one up from
    ///     the connection: a connection no registered builder supports, and that no database attached
    ///     itself to, is enough to run them all.
    /// </summary>
    public class OperationContextTests
    {
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        //Raw SQL, written as the test provider would write it.
        private const string Sql = "SELECT `Id`, `Label` FROM `sales`.`Parcels` WHERE `Id` = @Id";

        private static readonly Dictionary<string, Func<DatabaseTable<Parcel>, DatabaseTable<OcKeyed>, Task<string?>>> ViewOperations = new()
        {
            ["TableExists"] = async (view, _) => { await view.TableExists(Token); return null; },
            ["CreateTable"] = async (view, _) => { await view.CreateTable(Token); return null; },
            ["CreateTableIfRequired"] = async (view, _) => { await view.CreateTableIfRequired(Token); return null; },
            ["DropTable"] = async (view, _) => { await view.DropTable(Token); return null; },
            ["DropTableIfExists"] = async (view, _) => { await view.DropTableIfExists(Token); return null; },
            ["NewKey"] = async (_, keyed) => { await keyed.NewKey(Token); return null; },
            ["NewKeyOfTKey"] = async (_, keyed) => { await keyed.NewKey<string>(Token); return null; },
            ["Insert"] = async (view, _) => { await view.Insert(NewParcel(), Token); return null; },
            ["InsertReturning"] = async (view, _) => { await view.Insert<long>(NewParcel(), Token); return null; },
            ["BulkInsert"] = async (view, _) => { await view.BulkInsert([NewParcel()], Token); return null; },
            ["Update"] = async (view, _) => { await view.Update(NewParcel(), Token); return null; },
            ["UpdateColumn"] = async (view, _) => { await view.UpdateColumn(NewParcel(), "Label", "other", Token); return null; },
            ["Delete"] = async (view, _) => { await view.Delete(NewParcel(), Token); return null; },
            ["DeleteKey"] = async (view, _) => { await view.DeleteKey(3, Token); return null; },
            ["Query"] = async (view, _) => { await view.Query(Token); return null; },
            ["QueryFiltered"] = async (view, _) => { await view.Query(new { Label = "a" }, Token); return null; },
            ["QueryStream"] = async (view, _) => { await Drain(view.QueryStream(Token)); return null; },
            ["QueryStreamFiltered"] = async (view, _) => { await Drain(view.QueryStream(new { Label = "a" }, Token)); return null; },
            ["QuerySingle"] = async (view, _) => { await view.QuerySingle(new { Label = "a" }, Token); return null; },
            ["QueryKey"] = async (view, _) => { await view.QueryKey(3, Token); return null; },
            ["QueryKeys"] = async (view, _) => { await view.QueryKeys([1, 2, 3, 4], Token); return null; },
            ["Exists"] = async (view, _) => { await view.Exists(new { Label = "a" }, Token); return null; },
            ["BuildSelectStatement"] = async (view, _) => await view.BuildSelectStatement("WHERE 1=1", Token),
        };

        private static readonly Dictionary<string, Func<IDatabase, Task<string?>>> DatabaseOperations = new()
        {
            ["BuildSelectStatement"] = async db => await db.BuildSelectStatement<Parcel>("WHERE 1=1"),
            ["Query"] = async db => { await db.Query<Parcel>(); return null; },
            ["Query(sql)"] = async db => { await db.Query<Parcel>(Sql, new { Id = 3 }); return null; },
            ["Query(param)"] = async db => { await db.Query<Parcel>(new { Label = "a" }); return null; },
            ["QueryStream"] = async db => { await Drain(db.QueryStream<Parcel>(Token)); return null; },
            ["QueryStream(sql)"] = async db => { await Drain(db.QueryStream<Parcel>(Sql, new { Id = 3 }, Token)); return null; },
            ["QueryStream(param)"] = async db => { await Drain(db.QueryStream<Parcel>(new { Label = "a" }, Token)); return null; },
            ["QuerySingle(sql)"] = async db => { await db.QuerySingle<Parcel>(Sql, new { Id = 3 }); return null; },
            ["QuerySingle(param)"] = async db => { await db.QuerySingle<Parcel>(new { Label = "a" }); return null; },
            ["QueryKeys"] = async db => { await db.QueryKeys<Parcel>(["1", "2"]); return null; },
            ["Exists"] = async db => { await db.Exists<Parcel>(new { Label = "a" }); return null; },
            ["NewKey"] = async db => { await db.NewKey<OcKeyed>(); return null; },
            ["Insert"] = async db => { await db.Insert(NewParcel()); return null; },
            ["Update"] = async db => { await db.Update(NewParcel()); return null; },
            ["UpdateColumn"] = async db => { await db.Update(NewParcel(), "Label", "other"); return null; },
            ["DeleteKey"] = async db => { await db.DeleteKey<Parcel>(3); return null; },
            ["Execute"] = async db => { await db.Execute("DELETE FROM `sales`.`Parcels` WHERE `Id` = @Id", new { Id = 3 }); return null; },
        };

        public static TheoryData<string> ViewOperationNames => [.. ViewOperations.Keys];

        public static TheoryData<string> DatabaseOperationNames => [.. DatabaseOperations.Keys];

        private static Parcel NewParcel() => new() { Id = 3, Label = "a" };

        private static async Task Drain<T>(IAsyncEnumerable<T> rows)
        {
            await foreach (var _ in rows)
            {
            }
        }

        //Every command sent, and the statement an operation returned, was written by the test
        //provider: quoted with its backticks, which no other builder uses, or, for a catalog query
        //that names no table, with parameters it was shown.
        private static void AssertWrittenBy(TestProviderCommandBuilder builder, DetachedDatabase database, string? returned)
        {
            foreach (var command in database.Connections.SelectMany(c => c.Commands))
            {
                var parameters = command.Parameters.Cast<DbParameter>().ToList();
                Assert.True(command.CommandText.Contains('`', StringComparison.Ordinal)
                    || (parameters.Count > 0 && parameters.TrueForAll(p => builder.Prepared.Exists(prepared => ReferenceEquals(prepared.Parameter, p)))), command.CommandText);
            }

            if (returned is not null)
                Assert.Contains('`', returned);
        }

        [Theory]
        [MemberData(nameof(ViewOperationNames))]
        public async Task Every_operation_of_a_view_of_a_database_uses_the_command_builder_of_the_database(string operation)
        {
            var builder = new TestProviderCommandBuilder();
            foreach (var named in new[] { false, true })
            {
                var database = new DetachedDatabase(builder);
                var view = named ? database.Table<Parcel>("Archive") : database.Table<Parcel>();

                var returned = await ViewOperations[operation](view, database.Table<OcKeyed>());

                AssertWrittenBy(builder, database, returned);
            }
        }

        [Theory]
        [MemberData(nameof(DatabaseOperationNames))]
        public async Task Every_operation_of_a_database_uses_its_own_command_builder(string operation)
        {
            var builder = new TestProviderCommandBuilder();
            var database = new DetachedDatabase(builder);

            var returned = await DatabaseOperations[operation](database);

            AssertWrittenBy(builder, database, returned);
        }

        [Fact]
        public async Task A_check_given_to_the_context_runs_in_place_of_opening_the_connection()
        {
            var builder = new TestProviderCommandBuilder();
            var connection = new RecordingDatabase(builder).Open();
            connection.Close();
            var refused = new InvalidOperationException("The connection is closed.");
            var context = new OperationContext(connection, null, builder, new DatabaseOptions(), NullLogger.Instance)
            {
                BeforeOperation = _ => Task.FromException(refused)
            };

            var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => ConnectionExtensions.Insert(context, null, NewParcel(), Token));

            Assert.Same(refused, thrown);
            Assert.Equal(ConnectionState.Closed, connection.State);
            Assert.Empty(connection.Commands);
        }

        [Fact]
        public async Task Every_command_of_a_context_carries_its_transaction()
        {
            var builder = new TestProviderCommandBuilder();
            var connection = new RecordingDatabase(builder).Open();
            await using var transaction = new RecordingTransaction(connection);
            var context = new OperationContext(connection, transaction, builder, new DatabaseOptions(), NullLogger.Instance);

            await ConnectionExtensions.Execute(context, Sql, new { Id = 3 }, Token);
            await ConnectionExtensions.ReadRow<Parcel>(context, Sql, new { Id = 3 }, Token);
            await ConnectionExtensions.Query<Parcel>(context, null, Token);
            await Drain(ConnectionExtensions.QueryStream<Parcel>(context, new { Label = "a" }, Token));

            Assert.Equal(4, connection.Commands.Count);
            Assert.All(connection.Commands, command => Assert.Same(transaction, command.Transaction));
        }

        [Fact]
        public async Task The_trace_of_an_operation_goes_to_the_logger_and_level_of_its_context()
        {
            var builder = new TestProviderCommandBuilder();
            var ofTheConnection = new TraceLogger();
            var ofTheContext = new TraceLogger();
            var connection = new RecordingDatabase(builder, logger: ofTheConnection).Open();
            var context = new OperationContext(connection, null, builder, new DatabaseOptions { TraceLevel = LogLevel.Warning }, ofTheContext);

            await ConnectionExtensions.Insert(context, null, NewParcel(), Token);

            Assert.Empty(ofTheConnection.Entries);
            var entry = Assert.Single(ofTheContext.Entries);
            Assert.Equal(LogLevel.Warning, entry.Level);
            Assert.Contains("`sales`.`Parcels`", entry.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void The_context_of_a_connection_a_database_opened_carries_that_database_configuration()
        {
            var builder = new TestProviderCommandBuilder();
            var options = new DatabaseOptions();
            var logger = new TraceLogger();
            var connection = new RecordingDatabase(builder, options, logger).Open();

            var context = OperationContext.Of(connection, null);

            Assert.Same(builder, context.CommandBuilder);
            Assert.Same(options, context.Options);
            Assert.Same(logger, context.Logger);
            Assert.Null(context.Transaction);
        }

        private sealed class TraceLogger : ILogger
        {
            public List<(LogLevel Level, string Message)> Entries { get; } = [];

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => Entries.Add((logLevel, formatter(state, exception)));
        }

        /// <summary>
        ///     A database with a command builder whose connections carry no database configuration and
        ///     are of a type no registered builder supports, as a connection a session is given need not
        ///     be. Each wraps a recording connection, whose commands it hands out.
        /// </summary>
        private sealed class DetachedDatabase(ICommandBuilder commandBuilder)
            : BaseDatabase(commandBuilder, new DatabaseOptions(), NullLogger.Instance)
        {
            public List<RecordingDbConnection> Connections { get; } = [];

            public override Task<DbConnection> CreateConnection()
            {
                //A table that is there, for the operations that ask.
                var inner = new RecordingDbConnection { ScalarResult = 1 };
                Connections.Add(inner);
                return Task.FromResult<DbConnection>(new ForeignConnection(inner));
            }
        }

        private sealed class ForeignConnection(RecordingDbConnection inner) : DbConnection
        {
            [AllowNull]
            public override string ConnectionString { get => inner.ConnectionString; set => inner.ConnectionString = value; }

            public override string Database => inner.Database;
            public override string DataSource => inner.DataSource;
            public override string ServerVersion => inner.ServerVersion;
            public override ConnectionState State => inner.State;

            public override void ChangeDatabase(string databaseName) => inner.ChangeDatabase(databaseName);
            public override void Close() => inner.Close();
            public override void Open() => inner.Open();

            protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();
            protected override DbCommand CreateDbCommand() => inner.CreateCommand();
        }

        [Table("OcKeyed")]
        internal sealed class OcKeyed
        {
            [Column(Key = KeyType.SelfGeneratedKey, Length = 40)]
            public string Id { get; set; } = string.Empty;
        }
    }
}
