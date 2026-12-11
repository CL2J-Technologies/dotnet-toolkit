using System.Data.Common;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     Two databases of one provider in one container, each describing <see cref="CbiItem"/> in code
    ///     with a table and a column name of its own; the second is registered last. Each operation
    ///     writes and reads with the configuration of the database it was called on: the database
    ///     hands its own command builder to the operation, which never looks one up from the
    ///     connection, so a connection that carries no configuration (as a session's will not) still
    ///     gets the right one.
    /// </summary>
    public abstract class CommandBuilderIsolationTestsBase(IDatabaseFixture fixture) : IAsyncLifetime
    {
        private const string First = "cbi_first";
        private const string Second = "cbi_second";

        private ServiceProvider provider = null!;
        private IDatabase first = null!;
        private IDatabase second = null!;

        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        public async ValueTask InitializeAsync()
        {
            var services = new ServiceCollection();
            fixture.AddDatabase(services, First, o => o.ConnectionString = fixture.ConnectionString)
                .Entity<CbiItem>(e =>
                {
                    e.Table("CbiFirstItems");
                    e.Column(o => o.Label).Name("FirstLabel");
                });
            fixture.AddDatabase(services, Second, o => o.ConnectionString = fixture.ConnectionString)
                .Entity<CbiItem>(e =>
                {
                    e.Table("CbiSecondItems");
                    e.Column(o => o.Label).Name("SecondLabel");
                });
            provider = services.BuildServiceProvider();
            first = provider.GetRequiredKeyedService<IDatabase>(First);
            second = provider.GetRequiredKeyedService<IDatabase>(Second);

            foreach (var database in new[] { first, second })
            {
                await database.Table<CbiItem>().DropTableIfExists(Cancel);
                await database.Table<CbiItem>().CreateTable(Cancel);
            }
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var database in new[] { first, second })
                await database.Table<CbiItem>().DropTableIfExists(CancellationToken.None);
            await provider.DisposeAsync();
            GC.SuppressFinalize(this);
        }

        [Fact]
        public async Task Each_database_of_one_provider_writes_and_reads_with_its_own_configuration()
        {
            var id = await first.Table<CbiItem>().Insert<int>(new CbiItem { Label = "first" }, Cancel);
            await second.Table<CbiItem>().Insert(new CbiItem { Label = "second" }, Cancel);

            Assert.Equal("first", (await first.Table<CbiItem>().QueryKey(id, Cancel))!.Label);
            Assert.Equal(["first"], (await first.Table<CbiItem>().Query(Cancel)).Select(i => i.Label));
            Assert.Equal(["first"], (await first.Query<CbiItem>()).Select(i => i.Label));
            Assert.Equal(["second"], (await second.Table<CbiItem>().Query(Cancel)).Select(i => i.Label));

            var select = await first.Table<CbiItem>().BuildSelectStatement(cancellationToken: Cancel);
            Assert.Contains("FirstLabel", select, StringComparison.Ordinal);
            Assert.DoesNotContain("SecondLabel", select, StringComparison.Ordinal);
            Assert.Contains("FirstLabel", await first.BuildSelectStatement<CbiItem>(), StringComparison.Ordinal);
        }

        [Fact]
        public async Task A_database_whose_connections_carry_no_configuration_still_uses_its_own_command_builder()
        {
            //The first database's command builder, on connections no database attached itself to:
            //an operation that looked its builder up from the connection would get the process-wide
            //one of the provider, which knows neither the table nor the column.
            var detached = new DetachedDatabase(((BaseDatabase)first).CommandBuilder!, fixture);

            var id = await detached.Table<CbiItem>().Insert<int>(new CbiItem { Label = "detached" }, Cancel);
            await detached.Insert(new CbiItem { Label = "detached again" });

            Assert.Equal("detached", (await first.Table<CbiItem>().QueryKey(id, Cancel))!.Label);
            Assert.Equal(["detached", "detached again"], (await detached.Table<CbiItem>().Query(Cancel)).Select(i => i.Label).Order(StringComparer.Ordinal));
            Assert.Equal(["detached", "detached again"], (await detached.Query<CbiItem>()).Select(i => i.Label).Order(StringComparer.Ordinal));
            Assert.Contains("FirstLabel", await detached.Table<CbiItem>().BuildSelectStatement(cancellationToken: Cancel), StringComparison.Ordinal);
            Assert.Contains("FirstLabel", await detached.BuildSelectStatement<CbiItem>(), StringComparison.Ordinal);
            Assert.Empty(await second.Table<CbiItem>().Query(Cancel));
        }

        //A database with a command builder whose connections are the fixture's own: open, and with
        //no database configuration attached to them.
        private sealed class DetachedDatabase(ICommandBuilder commandBuilder, IDatabaseFixture fixture)
            : BaseDatabase(commandBuilder, new DatabaseOptions(), NullLogger.Instance)
        {
            public override Task<DbConnection> CreateConnection() => fixture.OpenAsync();
        }
    }

    /// <summary>One class, given a table and a column name in code by each of two databases.</summary>
    public sealed class CbiItem
    {
        public int Id { get; set; }

        public string Label { get; set; } = string.Empty;
    }
}
