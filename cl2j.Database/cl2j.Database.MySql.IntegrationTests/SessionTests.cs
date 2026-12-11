using System.Data.Common;
using cl2j.Database.Databases;
using cl2j.Database.IntegrationTests;
using Xunit;

namespace cl2j.Database.MySql.IntegrationTests
{
    /// <summary>
    ///     MySQL's run of the shared <see cref="cl2j.Database.IntegrationTests.SessionTestsBase"/>.
    ///     <c>MySqlTransaction.Connection</c> is <c>null</c> once the transaction is committed or
    ///     disposed, so the session's check reports it.
    /// </summary>
    [Collection(MySqlTestGroup.Name)]
    public class SessionTests(MySqlFixture fixture) : SessionTestsBase(fixture)
    {
        //InnoDB reads a committed snapshot without waiting for the writer.
        protected override string CommittedCountSql => "SELECT COUNT(*) FROM [SessionRows] WHERE [Id] = @Id";

        //MySqlConnector sets the level for the next transaction just before starting it; inside it,
        //@@transaction_isolation reports that level, where the session default is REPEATABLE-READ.
        //(The performance schema, which would name the running transaction's own, is closed to the
        //test user.)
        protected override async Task<string?> ReadIsolationLevel(IDatabaseSession session)
        {
            await using DbCommand command = session.Connection.CreateCommand();
            command.Transaction = session.Transaction;
            command.CommandText = "SELECT @@transaction_isolation";
            var level = (string?)await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
            return level?.Replace('-', ' ').ToLowerInvariant();
        }
    }
}
