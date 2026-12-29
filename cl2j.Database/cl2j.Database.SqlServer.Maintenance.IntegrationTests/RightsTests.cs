using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace cl2j.Database.SqlServer.Maintenance.IntegrationTests
{
    [Collection(ServerCollection.Name)]
    public class RightsTests(ServerFixture server)
    {
        private const string Ddl = "ALTER ROLE db_ddladmin ADD MEMBER {0}";
        private const string State = "GRANT VIEW DATABASE STATE TO {0}";
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        private static MaintenanceStore Store(string connectionString) => new(connectionString, TimeSpan.FromMinutes(2), NullLogger.Instance);

        private async Task<TestDatabase> TwoTables()
        {
            var database = await server.CreateDatabase();
            await database.HalfEmptyTable("dbo.a", "pk_a");
            await database.HalfEmptyTable("dbo.b", "pk_b", rows: 100);
            await database.Execute("UPDATE STATISTICS dbo.a", "UPDATE dbo.a SET filler = 'x'");
            return database;
        }

        [Fact]
        public async Task The_recommended_login_can_do_both_operations()
        {
            var database = await TwoTables();
            var store = Store(await database.Login(Ddl, State));

            var rights = await store.GetRights(Token);

            Assert.Empty(rights.Refused);
            Assert.Equal(2, rights.Tables);
            Assert.True(rights.SeesEveryTable);
            Assert.True(rights.CanReadState);
            Assert.False(rights.ReadOnly);
            Assert.True(rights.HasOnlineRebuild);

            var statistic = Assert.Single(await store.GetStatistics(Token), s => s.Table == "a");
            await store.UpdateStatistic(statistic, true, Token);
            var index = Assert.Single(await store.GetIndexes(10, Token), i => i.Table == "a");
            Assert.NotNull(await store.Measure(index, Token));
            await store.RebuildIndex(index, 90, online: true, TimeSpan.FromMinutes(1), Token);
            Assert.True(await database.Fullness("dbo.a") > 80);
        }

        [Fact]
        public async Task Alter_alone_has_every_table_refused_and_not_an_empty_list()
        {
            var database = await TwoTables();
            var login = await database.Login("GRANT ALTER ON dbo.a TO {0}", "GRANT ALTER ON dbo.b TO {0}", State);

            var rights = await Store(login).GetRights(Token);

            Assert.Equal(["a", "b"], rights.Refused.Select(t => t.Table).Order(StringComparer.Ordinal));
            Assert.Equal(2, rights.Tables);
            Assert.False(rights.SeesEveryTable);
            //The server answers with nothing and no error: the reason why the rights are asked first.
            Assert.Empty(await Store(login).GetStatistics(Token));
        }

        [Fact]
        public async Task The_one_table_without_rights_is_the_only_one_refused()
        {
            var database = await TwoTables();
            var login = await database.Login("GRANT ALTER, SELECT ON dbo.a TO {0}", "GRANT SELECT ON dbo.b TO {0}", "GRANT VIEW DEFINITION TO {0}", State);

            var rights = await Store(login).GetRights(Token);

            var refused = Assert.Single(rights.Refused);
            Assert.Equal(("dbo", "b"), (refused.Schema, refused.Table));
            Assert.True(refused.Pages > 0);
            Assert.True(rights.SeesEveryTable);
        }

        [Fact]
        public async Task A_login_that_may_not_see_every_table_is_said_to_be_so()
        {
            var database = await TwoTables();
            var login = await database.Login("GRANT ALTER, SELECT ON dbo.a TO {0}", State);

            var rights = await Store(login).GetRights(Token);

            Assert.Empty(rights.Refused);
            Assert.Equal(1, rights.Tables);
            Assert.False(rights.SeesEveryTable);
        }

        [Fact]
        public async Task The_owner_of_the_database_sees_every_table()
        {
            var database = await TwoTables();

            var rights = await Store(await database.Login("ALTER ROLE db_owner ADD MEMBER {0}")).GetRights(Token);

            Assert.Empty(rights.Refused);
            Assert.True(rights.SeesEveryTable);
            Assert.True(rights.CanReadState);
        }

        [Theory]
        [InlineData(false, "")]
        [InlineData(true, "GRANT VIEW DATABASE PERFORMANCE STATE TO {0}")]
        public async Task The_right_to_read_the_state_of_the_database_is_told(bool expected, string grant)
        {
            var database = await TwoTables();
            var login = await database.Login(grant.Length == 0 ? [Ddl] : [Ddl, grant]);

            var rights = await Store(login).GetRights(Token);

            Assert.Equal(expected, rights.CanReadState);
        }

        [Fact]
        public async Task A_read_only_database_is_told()
        {
            var database = await TwoTables();
            await database.Execute($"ALTER DATABASE {database.Name} SET READ_ONLY WITH ROLLBACK IMMEDIATE");

            Assert.True((await Store(database.ConnectionString).GetRights(Token)).ReadOnly);
        }
    }
}
