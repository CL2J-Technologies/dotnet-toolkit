using System.Diagnostics.Metrics;
using cl2j.Database.Databases;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;

namespace cl2j.Database.PostgreSql.IntegrationTests
{
    /// <summary>
    ///     What the driver does with a configuration the library passes through to it. Each test pins
    ///     a behaviour a major version of Npgsql changed, or could change, without the library's
    ///     code changing.
    /// </summary>
    [Collection(PostgreSqlGroup.Name)]
    public class NpgsqlDefaultsTests(PostgreSqlFixture fixture) : IAsyncLifetime
    {
        public async ValueTask InitializeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<PgShortRow>().DropTableIfExists();
            await session.Table<PgShortRow>().CreateTable();
        }

        public async ValueTask DisposeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<PgShortRow>().DropTableIfExists();
            await session.Execute("DROP FUNCTION IF EXISTS pg_slow_insert() CASCADE");
            GC.SuppressFinalize(this);
        }

        private PostgreSqlDatabase Database(string extra, DatabaseOptions? options = null)
            => new($"{fixture.ConnectionString};{extra}", options ?? new DatabaseOptions(), NullLogger.Instance, new PostgreSqlCommandBuilder());

        [Theory]
        [InlineData("Multiplexing=true")]
        [InlineData("Multiplexing=false")]
        [InlineData("Write Coalescing Buffer Threshold Bytes=1000")]
        public async Task A_connection_string_with_a_multiplexing_keyword_is_refused(string keyword)
        {
            //Npgsql 11 removed multiplexing: the keywords are refused even when they turn it off.
            var database = Database(keyword);

            await Assert.ThrowsAsync<ArgumentException>(() => database.OpenSession(TestContext.Current.CancellationToken));
        }

        [Fact]
        public async Task A_pool_is_labelled_in_the_metrics_with_the_application_name()
        {
            var pools = new HashSet<string>(StringComparer.Ordinal);
            using var listener = new MeterListener
            {
                InstrumentPublished = (instrument, meters) =>
                {
                    if (instrument.Meter.Name == "Npgsql")
                        meters.EnableMeasurementEvents(instrument);
                }
            };
            listener.SetMeasurementEventCallback<int>((_, _, tags, _) =>
            {
                foreach (var tag in tags)
                {
                    if (tag.Key == "db.client.connection.pool.name" && tag.Value is string pool)
                        pools.Add(pool);
                }
            });
            listener.Start();

            await using var session = await Database("Application Name=cl2j-pool-label").OpenSession(TestContext.Current.CancellationToken);
            listener.RecordObservableInstruments();

            Assert.Contains("cl2j-pool-label", pools);
        }

        [Fact]
        public async Task A_bulk_insert_timeout_of_zero_outlasts_the_command_timeout_of_the_connection()
        {
            //Zero means no limit (DatabaseOptions.GetBulkInsertTimeoutSeconds), whatever the
            //connection string says about commands.
            await using (var setup = await fixture.OpenAsync())
            {
                await fixture.Database.Use(setup).Execute("CREATE FUNCTION pg_slow_insert() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN PERFORM pg_sleep(2); RETURN NEW; END $$", null, TestContext.Current.CancellationToken);
                await fixture.Database.Use(setup).Execute("CREATE TRIGGER slow BEFORE INSERT ON \"PgShort\" FOR EACH ROW EXECUTE FUNCTION pg_slow_insert()", null, TestContext.Current.CancellationToken);
            }

            var database = Database("Command Timeout=1;Timeout=1", new DatabaseOptions { BulkInsertTimeout = TimeSpan.Zero });
            await using var connectionSession = await database.OpenSession(TestContext.Current.CancellationToken);

            await connectionSession.Table<PgShortRow>().BulkInsert([new PgShortRow { Id = "slow", Code = "abc" }], TestContext.Current.CancellationToken);

            await using var check = await fixture.OpenAsync();
            var checkSession = fixture.Database.Use(check);
            Assert.Single(await checkSession.Table<PgShortRow>().Query(TestContext.Current.CancellationToken));
        }
    }
}
