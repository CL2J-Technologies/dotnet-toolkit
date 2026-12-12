using System.Data;
using System.Data.Common;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     While a bulk insert writes on a connection, no operation of the library is run on that
    ///     connection: it is refused before anything is sent.
    /// </summary>
    public class BulkWriteGuardTests
    {
        private const string Refusal = "A bulk insert is writing on this connection; the source should read its data first or use another connection.";

        private static CancellationToken Token => TestContext.Current.CancellationToken;

        private sealed class Writing : TestProviderCommandBuilder
        {
            public Func<BulkWrite, Task> During { get; set; } = _ => Task.CompletedTask;

            protected override Task WriteBulkAsync(BulkWrite write, CancellationToken cancellationToken) => During(write);
        }

        private static Parcel Parcel() => new() { Id = 1, Label = "one" };

        private static async Task First<T>(IAsyncEnumerable<T> rows)
        {
            await foreach (var _ in rows)
                break;
        }

        private static DatabaseTable<Parcel> View(DbConnection connection) => connection.Table<Parcel>();

        //Every way to send a command over a connection the caller holds.
        private static readonly Dictionary<string, Func<DbConnection, IDatabaseSession, Task>> Operations = new()
        {
            ["TableExists"] = (c, _) => c.TableExists<Parcel>(),
            ["CreateTable"] = (c, _) => c.CreateTable<Parcel>(),
            ["CreateTableIfRequired"] = (c, _) => c.CreateTableIfRequired<Parcel>(),
            ["DropTable"] = (c, _) => c.DropTable<Parcel>(),
            ["DropTableIfExists"] = (c, _) => c.DropTableIfExists<Parcel>(),
            ["Insert"] = (c, _) => c.Insert(Parcel()),
            ["Insert<TOut>"] = (c, _) => c.Insert<Parcel, int>(Parcel()),
            ["BulkInsert"] = (c, _) => c.BulkInsert([Parcel()], Token),
            ["Update"] = (c, _) => c.Update(Parcel()),
            ["UpdateColumn"] = (c, _) => c.UpdateColumn(Parcel(), "Label", "two"),
            ["Delete"] = (c, _) => c.Delete(Parcel()),
            ["DeleteKey"] = (c, _) => c.DeleteKey<Parcel>(1),
            ["Execute"] = (c, _) => c.Execute("DELETE"),
            ["Query"] = (c, _) => c.Query<Parcel>(),
            ["Query(sql)"] = (c, _) => c.Query<Parcel>("SELECT 1"),
            ["QueryStream"] = (c, _) => First(c.QueryStream<Parcel>()),
            ["QueryStream(sql)"] = (c, _) => First(c.QueryStream<Parcel>("SELECT 1")),
            ["QuerySingle(sql)"] = (c, _) => c.QuerySingle<Parcel>("SELECT 1", (object?)null),
            ["QuerySingle(filter)"] = (c, _) => c.QuerySingle<Parcel>(new { Label = "one" }),
            ["QueryKey"] = (c, _) => c.QueryKey<Parcel>(1),
            ["QueryKeys"] = (c, _) => c.QueryKeys<Parcel>([1]),
            ["Table.TableExists"] = (c, _) => View(c).TableExists(Token),
            ["Table.CreateTable"] = (c, _) => View(c).CreateTable(Token),
            ["Table.CreateTableIfRequired"] = (c, _) => View(c).CreateTableIfRequired(Token),
            ["Table.DropTable"] = (c, _) => View(c).DropTable(Token),
            ["Table.DropTableIfExists"] = (c, _) => View(c).DropTableIfExists(Token),
            ["Table.Insert"] = (c, _) => View(c).Insert(Parcel(), Token),
            ["Table.BulkInsert"] = (c, _) => View(c).BulkInsert([Parcel()], Token),
            ["Table.Update"] = (c, _) => View(c).Update(Parcel(), Token),
            ["Table.UpdateColumn"] = (c, _) => View(c).UpdateColumn(Parcel(), "Label", "two", Token),
            ["Table.Delete"] = (c, _) => View(c).Delete(Parcel(), Token),
            ["Table.DeleteKey"] = (c, _) => View(c).DeleteKey(1, Token),
            ["Table.Query"] = (c, _) => View(c).Query(Token),
            ["Table.QueryStream"] = (c, _) => First(View(c).QueryStream(Token)),
            ["Table.QuerySingle"] = (c, _) => View(c).QuerySingle(new { Label = "one" }, Token),
            ["Table.QueryKey"] = (c, _) => View(c).QueryKey(1, Token),
            ["Table.QueryKeys"] = (c, _) => View(c).QueryKeys([1], Token),
            ["Table.Exists"] = (c, _) => View(c).Exists(new { Label = "one" }, Token),
            ["Table(name).Insert"] = (c, _) => c.Table<Parcel>("Archive").Insert(Parcel(), Token),
            ["Session.Execute"] = (_, s) => s.Execute("DELETE", null, Token),
            ["Session.Query"] = (_, s) => s.Query<Parcel>("SELECT 1", null, Token),
            ["Session.QuerySingle"] = (_, s) => s.QuerySingle<Parcel>("SELECT 1", null, Token),
            ["Session.QueryStream"] = (_, s) => First(s.QueryStream<Parcel>("SELECT 1", null, Token)),
            ["Session.Sql.Execute"] = (_, s) => s.Sql($"DELETE").Execute(Token),
            ["Session.Sql.Query"] = (_, s) => s.Sql($"SELECT 1").Query<Parcel>(Token),
            ["Session.Sql.QuerySingle"] = (_, s) => s.Sql($"SELECT 1").QuerySingle<Parcel>(Token),
            ["Session.Sql.QueryStream"] = (_, s) => First(s.Sql($"SELECT 1").QueryStream<Parcel>(Token)),
            ["Session.Table.Insert"] = (_, s) => s.Table<Parcel>().Insert(Parcel(), Token),
            ["Session.Table.BulkInsert"] = (_, s) => s.Table<Parcel>().BulkInsert([Parcel()], Token),
        };

        public static TheoryData<string> Names => [.. Operations.Keys];

        [Theory]
        [MemberData(nameof(Names))]
        public async Task An_operation_on_the_connection_being_written_is_refused_before_anything_is_sent(string operation)
        {
            var builder = new Writing();
            var database = new RecordingDatabase(builder);
            var connection = database.Open();
            await using var session = database.Use(connection);
            Exception? failure = null;
            var sent = -1;
            builder.During = async _ =>
            {
                builder.During = _ => Task.CompletedTask;
                var before = connection.Commands.Count;
                failure = await Record.ExceptionAsync(() => Operations[operation](connection, session));
                sent = connection.Commands.Count - before;
            };

            await connection.BulkInsert([Parcel()], Token);

            Assert.Equal(Refusal, Assert.IsType<InvalidOperationException>(failure).Message);
            Assert.Equal(0, sent);
        }

        [Fact]
        public async Task The_connection_is_free_again_once_the_bulk_insert_is_over()
        {
            var builder = new Writing();
            var connection = new RecordingDatabase(builder).Open();

            await connection.BulkInsert([Parcel()], Token);

            await connection.Execute("DELETE");
        }

        [Fact]
        public async Task The_connection_is_free_again_after_a_bulk_insert_that_failed()
        {
            var builder = new Writing { During = _ => throw new InvalidDataException() };
            var connection = new RecordingDatabase(builder).Open();

            await Assert.ThrowsAsync<InvalidDataException>(() => connection.BulkInsert([Parcel()], Token));

            await connection.Execute("DELETE");
        }

        [Fact]
        public async Task Another_connection_is_not_refused()
        {
            var builder = new Writing();
            var database = new RecordingDatabase(builder);
            var other = database.Open();
            builder.During = _ => other.Execute("DELETE");

            await database.Open().BulkInsert([Parcel()], Token);

            Assert.Single(other.Commands);
        }

        [Fact]
        public async Task A_direct_bulk_insert_of_the_builder_holds_its_connection_too()
        {
            var builder = new Writing();
            var connection = new RecordingDbConnection();
            var database = new RecordingDatabase(builder);
            builder.During = async _ =>
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => database.Use(connection).Execute("DELETE", null, Token));
                await Assert.ThrowsAsync<InvalidOperationException>(() => builder.BulkInsert(connection, [Parcel()], Token));
            };

            await builder.BulkInsert(connection, [Parcel()], Token);

            Assert.Empty(connection.Commands);
        }

        //A builder that is handed a collection would read the whole source before it is refused.
        [Fact]
        public async Task A_bulk_insert_of_another_kind_of_builder_is_refused_before_it_reads_its_source()
        {
            var writing = new Writing();
            var connection = new RecordingDatabase(writing).Open();
            var foreign = new RecordingDatabase(ForeignCommandBuilder.Around(new Writing())).Use(connection);
            var read = 0;
            Exception? failure = null;
            writing.During = async _ => failure = await Record.ExceptionAsync(
                () => foreign.Table<Parcel>().BulkInsert(Enumerable.Range(0, 3).Select(_ => { ++read; return Parcel(); }), Token));

            await connection.BulkInsert([Parcel()], Token);

            Assert.IsType<InvalidOperationException>(failure);
            Assert.Equal(0, read);
        }

        [Fact]
        public void Asking_about_a_connection_no_bulk_insert_writes_on_allocates_nothing()
        {
            var connection = new RecordingDbConnection();
            BulkWriteGuard.ThrowIfWriting(connection);
            var before = GC.GetAllocatedBytesForCurrentThread();

            for (var i = 0; i < 1000; ++i)
                BulkWriteGuard.ThrowIfWriting(connection);

            Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
        }

        private sealed class CountingTransaction(DbConnection connection) : DbTransaction
        {
            public int Commits { get; private set; }
            public int Rollbacks { get; private set; }
            public override IsolationLevel IsolationLevel => IsolationLevel.ReadCommitted;
            protected override DbConnection DbConnection => connection;
            public override void Commit() => ++Commits;
            public override void Rollback() => ++Rollbacks;
        }

        //A session that owns its connection and its transaction, as BeginTransaction gives one.
        private static (IDatabaseSession Session, RecordingDbConnection Connection, CountingTransaction Transaction) Owned(Writing builder)
        {
            var database = new RecordingDatabase(builder);
            var connection = database.Open();
            var transaction = new CountingTransaction(connection);
            var configuration = new DatabaseContext(builder, new DatabaseOptions(), NullLogger.Instance);

            return (DatabaseSession.Owning(database, configuration, connection, transaction), connection, transaction);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task A_session_is_neither_committed_nor_rolled_back_while_its_connection_is_written(bool commit)
        {
            var builder = new Writing();
            var (session, _, transaction) = Owned(builder);
            Exception? failure = null;
            builder.During = async _ => failure = await Record.ExceptionAsync(() => commit ? session.Commit(Token) : session.Rollback(Token));

            await session.Table<Parcel>().BulkInsert([Parcel()], Token);

            Assert.Equal(Refusal, Assert.IsType<InvalidOperationException>(failure).Message);
            Assert.Equal(0, transaction.Commits + transaction.Rollbacks);
            //Refused, not finished: it is committed once the bulk insert is over.
            await session.Commit(Token);
            Assert.Equal(1, transaction.Commits);
        }

        [Fact]
        public async Task Disposing_a_session_while_its_connection_is_written_does_not_throw_and_leaves_it_to_a_later_disposal()
        {
            var builder = new Writing();
            var (session, connection, transaction) = Owned(builder);
            var during = (Rollbacks: -1, Disposed: true);
            builder.During = async _ =>
            {
                await session.DisposeAsync();
                during = (transaction.Rollbacks, connection.WasDisposed);
            };

            await session.Table<Parcel>().BulkInsert([Parcel()], Token);

            Assert.Equal((0, false), during);
            await session.DisposeAsync();
            Assert.Equal(1, transaction.Rollbacks);
            Assert.True(connection.WasDisposed);
        }
    }
}
