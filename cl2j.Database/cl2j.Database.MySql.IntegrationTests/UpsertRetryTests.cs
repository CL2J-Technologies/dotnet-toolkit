using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using cl2j.Database.IntegrationTests;
using cl2j.Database.Keys;
using MySqlConnector;
using Xunit;

namespace cl2j.Database.MySql.IntegrationTests
{
    /// <summary>
    ///     The second run of an upsert the server ended to break a deadlock. A trigger raises the
    ///     error of a deadlock, the first time or every time, and counts the attempts in a table no
    ///     rollback empties.
    /// </summary>
    [Collection(MySqlTestGroup.Name)]
    public class UpsertRetryTests(MySqlFixture fixture) : IAsyncLifetime
    {
        private const int Deadlock = 1213;

        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        private IDatabase Database => fixture.Database;

        public async ValueTask InitializeAsync()
        {
            await Drop();
            await Database.Table<UpsDeadlocked>().CreateTable(Cancel);
            await Execute("CREATE TABLE `UpsAttempts` (`n` int NOT NULL) ENGINE=MyISAM");
        }

        public async ValueTask DisposeAsync()
        {
            await Drop();
            GC.SuppressFinalize(this);
        }

        private async Task Drop()
        {
            await Execute("DROP TABLE IF EXISTS `UpsDeadlocked`");
            await Execute("DROP TABLE IF EXISTS `UpsAttempts`");
        }

        private async Task Execute(string sql)
        {
            await using var connection = await fixture.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(CancellationToken.None);
        }

        private async Task<long> Attempts()
        {
            await using var connection = await fixture.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM `UpsAttempts`";
            return (long)(await command.ExecuteScalarAsync(Cancel))!;
        }

        //As root: with the binary log on, the user of the tests may not create a trigger.
        private async Task DeadlockUpTo(int attempts)
        {
            var root = new MySqlConnectionStringBuilder(fixture.ConnectionString) { UserID = "root" };
            await using var connection = await MySqlFixture.OpenAsync(root.ConnectionString);
            await using var command = connection.CreateCommand();
            command.CommandText = $"""
                CREATE TRIGGER `ups_deadlocked` BEFORE INSERT ON `UpsDeadlocked` FOR EACH ROW BEGIN
                    INSERT INTO `UpsAttempts` VALUES (1);
                    IF (SELECT COUNT(*) FROM `UpsAttempts`) <= {attempts} THEN
                        SIGNAL SQLSTATE '40001' SET MYSQL_ERRNO = 1213, MESSAGE_TEXT = 'deadlock raised by the test';
                    END IF;
                END
                """;
            await command.ExecuteNonQueryAsync(Cancel);
        }

        private static UpsDeadlocked Item => new() { Id = "a", Code = "c" };

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task A_deadlock_is_run_again(bool upsert)
        {
            await DeadlockUpTo(1);

            if (upsert)
                await Database.Table<UpsDeadlocked>().Upsert(Item, Cancel);
            else
                Assert.True(await Database.Table<UpsDeadlocked>().InsertIfNotExists(Item, Cancel));

            Assert.Equal("c", Assert.Single(await Database.Table<UpsDeadlocked>().Query(Cancel)).Code);
            Assert.Equal(2, await Attempts());
        }

        [Fact]
        public async Task A_deadlock_on_a_session_reaches_the_caller()
        {
            await DeadlockUpTo(1);
            await using var session = await Database.OpenSession(Cancel);

            var error = await Assert.ThrowsAsync<MySqlException>(() => session.Table<UpsDeadlocked>().Upsert(Item, Cancel));

            Assert.Equal((Deadlock, 1L), (error.Number, await Attempts()));
        }
    }

    [Table("UpsDeadlocked")]
    public sealed class UpsDeadlocked
    {
        [Column(IsKey = true, KeySource = KeySource.Caller, Length = 40)]
        public string Id { get; set; } = string.Empty;

        [Column(Length = 40)]
        public string Code { get; set; } = string.Empty;
    }
}
