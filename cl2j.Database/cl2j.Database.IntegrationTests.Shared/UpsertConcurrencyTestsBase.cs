using System.Data.Common;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using cl2j.Database.Keys;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary><c>Upsert</c> and <c>InsertIfNotExists</c> from several connections at once, against a real server.</summary>
    public abstract class UpsertConcurrencyTestsBase(IDatabaseFixture fixture) : IAsyncLifetime
    {
        private const int Connections = 8;
        private const int Keys = 500;

        private ServiceProvider provider = null!;

        protected IDatabaseFixture Fixture => fixture;

        protected IDatabase Database { get; private set; } = null!;

        /// <summary>False for a server that cannot choose the index, and so matches the primary key only.</summary>
        protected virtual bool OtherMatch => true;

        protected static CancellationToken Cancel => TestContext.Current.CancellationToken;

        public async ValueTask InitializeAsync()
        {
            var services = new ServiceCollection();
            fixture.AddDatabase(services, null, o => o.ConnectionString = fixture.ConnectionString);
            provider = services.BuildServiceProvider();
            Database = provider.GetRequiredService<IDatabase>();

            await DropTables(Cancel);
            await Database.Table<UpsRace>().CreateTable(Cancel);
            await Database.Table<UpsRaceCoded>().CreateTable(Cancel);
            await Execute(TestSql.Quote(fixture, "CREATE UNIQUE INDEX [ux_UpsRacesCoded_Code] ON [UpsRacesCoded] ([Code])"));
        }

        public async ValueTask DisposeAsync()
        {
            await DropTables(CancellationToken.None);
            await provider.DisposeAsync();
            GC.SuppressFinalize(this);
        }

        private async Task DropTables(CancellationToken cancellationToken)
        {
            await Database.Table<UpsRace>().DropTableIfExists(cancellationToken);
            await Database.Table<UpsRaceCoded>().DropTableIfExists(cancellationToken);
        }

        protected async Task Execute(string sql)
        {
            await using var connection = await fixture.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(Cancel);
        }

        //Each on a session of its own, so on a connection of its own, released together. Every one
        //writes the same keys, in the same order, so that they meet on them.
        private async Task<int> Together(Func<IDatabaseSession, int, int, Task<bool>> write)
        {
            var sessions = new List<IDatabaseSession>();
            try
            {
                for (var i = 0; i < Connections; i++)
                    sessions.Add(await Database.OpenSession(Cancel));

                var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var writers = sessions.Select((session, connection) => Task.Run(async () =>
                {
                    await released.Task;
                    var added = 0;
                    for (var key = 0; key < Keys; key++)
                        if (await write(session, connection, key))
                            added++;
                    return added;
                }, Cancel)).ToList();

                released.SetResult();
                return (await Task.WhenAll(writers)).Sum();
            }
            finally
            {
                foreach (var session in sessions)
                    await session.DisposeAsync();
            }
        }

        private static UpsRace Race(int key, int connection) => new() { Id = $"key-{key}", Writer = connection };

        private static UpsRaceCoded Coded(int key, int connection) => new() { Id = $"key-{key}", Code = $"code-{key}", Writer = connection };

        //The key of this one is left to the generator: every connection brings another.
        private static UpsRaceCoded ByCode(int key, int connection) => new() { Code = $"code-{key}", Writer = connection };

        [Fact]
        public async Task Upsert_of_the_same_new_keys_at_once_gives_one_row_each_and_no_error()
        {
            await Together(async (session, connection, key) =>
            {
                await session.Table<UpsRace>().Upsert(Race(key, connection), Cancel);
                return false;
            });

            Assert.Equal(Keys, (await Database.Table<UpsRace>().Query(Cancel)).Count);
        }

        [Fact]
        public async Task InsertIfNotExists_of_the_same_new_keys_at_once_answers_true_once_each()
        {
            var added = await Together((session, connection, key) => session.Table<UpsRace>().InsertIfNotExists(Race(key, connection), Cancel));

            Assert.Equal(Keys, added);
            Assert.Equal(Keys, (await Database.Table<UpsRace>().Query(Cancel)).Count);
        }

        [Fact]
        public async Task Upsert_at_once_under_a_second_unique_index_gives_one_row_each_and_no_error()
        {
            await Together(async (session, connection, key) =>
            {
                await session.Table<UpsRaceCoded>().Upsert(Coded(key, connection), Cancel);
                return false;
            });

            Assert.Equal(Keys, (await Database.Table<UpsRaceCoded>().Query(Cancel)).Count);
        }

        [Fact]
        public async Task InsertIfNotExists_at_once_under_a_second_unique_index_answers_true_once_each()
        {
            var added = await Together((session, connection, key) => session.Table<UpsRaceCoded>().InsertIfNotExists(Coded(key, connection), Cancel));

            Assert.Equal(Keys, added);
        }

        [Fact]
        public async Task Upsert_at_once_by_a_unique_column_gives_one_row_each_and_no_error()
        {
            Assert.SkipUnless(OtherMatch, "The server matches the primary key only.");

            await Together(async (session, connection, key) =>
            {
                await session.Table<UpsRaceCoded>().Upsert(ByCode(key, connection), x => x.Code, cancellationToken: Cancel);
                return false;
            });

            Assert.Equal(Keys, (await Database.Table<UpsRaceCoded>().Query(Cancel)).Count);
        }

        [Fact]
        public async Task InsertIfNotExists_at_once_by_a_unique_column_answers_true_once_each()
        {
            Assert.SkipUnless(OtherMatch, "The server matches the primary key only.");

            var added = await Together((session, connection, key) => session.Table<UpsRaceCoded>().InsertIfNotExists(ByCode(key, connection), x => x.Code, Cancel));

            Assert.Equal(Keys, added);
        }

        //Another connection holds the row in a transaction: the call waits for it until it is
        //cancelled. What it began is then closed, and the next call of the session is committed.
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task A_call_cancelled_while_it_waits_leaves_no_transaction_and_a_usable_session(bool upsert)
        {
            await Database.Table<UpsRace>().Insert(Race(1, 0), Cancel);

            await using var connection = await fixture.OpenAsync();
            var table = Database.Use(connection).Table<UpsRace>();

            await using (var holder = await Database.BeginTransaction(cancellationToken: Cancel))
            {
                //InsertIfNotExists waits on a row being added, Upsert on a row being written too.
                var held = upsert ? 1 : 2;
                if (upsert)
                    await holder.Table<UpsRace>().Update(Race(held, 9), Cancel);
                else
                    await holder.Table<UpsRace>().Insert(Race(held, 9), Cancel);

                using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
                cancel.CancelAfter(TimeSpan.FromSeconds(1));

                var error = await Record.ExceptionAsync(() => upsert
                    ? table.Upsert(Race(held, 5), cancel.Token)
                    : table.InsertIfNotExists(Race(held, 5), cancel.Token));

                Assert.NotNull(error);
                Assert.True(cancel.IsCancellationRequested);
                await AssertNoTransaction(connection);
                await holder.Rollback(Cancel);
            }

            await table.Upsert(Race(3, 7), Cancel);

            //Read by another connection: the call is committed, so nothing held it in a transaction.
            Assert.Equal(7, (await Database.Table<UpsRace>().QueryKey("key-3", Cancel))!.Writer);
        }

        /// <summary>For a server that says how deep in transactions a connection is.</summary>
        protected virtual Task AssertNoTransaction(DbConnection connection) => Task.CompletedTask;
    }

    [Table("UpsRaces")]
    public sealed class UpsRace
    {
        [Column(IsKey = true, KeySource = KeySource.Caller, Length = 40)]
        public string Id { get; set; } = string.Empty;

        public int Writer { get; set; }
    }

    [Table("UpsRacesCoded")]
    public sealed class UpsRaceCoded
    {
        [Column(IsKey = true, KeyPrefix = "race_", Length = 60)]
        public string Id { get; set; } = string.Empty;

        //Declared, so that SQL Server seeks its index: see the documentation on match.
        [Column(TypeName = "varchar(40)")]
        public string Code { get; set; } = string.Empty;

        public int Writer { get; set; }
    }
}
