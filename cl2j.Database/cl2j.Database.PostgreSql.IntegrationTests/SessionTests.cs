using System.Data.Common;
using cl2j.Database.Databases;
using cl2j.Database.IntegrationTests;
using Xunit;

namespace cl2j.Database.PostgreSql.IntegrationTests
{
    /// <summary>
    ///     PostgreSQL's run of the shared <see cref="SessionTestsBase"/>. <c>NpgsqlTransaction.Connection</c>
    ///     is kept after a commit or a rollback: the session's check sees the end from
    ///     <c>IsolationLevel</c>, which throws <see cref="InvalidOperationException"/> on a completed
    ///     transaction, and wraps that exception. Once the transaction is disposed, reading
    ///     <c>Connection</c> throws <see cref="ObjectDisposedException"/>, which is wrapped too.
    /// </summary>
    [Collection(PostgreSqlGroup.Name)]
    public class SessionTests(PostgreSqlFixture fixture) : SessionTestsBase(fixture)
    {
        //A reader sees the committed rows without waiting for the writer.
        protected override string CommittedCountSql => "SELECT COUNT(*) FROM [SessionRows] WHERE [Id] = @Id";

        protected override EndedTransaction AfterCommit => EndedTransaction.ConnectionKept;

        protected override EndedTransaction AfterDispose => EndedTransaction.Throws;

        protected override async Task<string?> ReadIsolationLevel(IDatabaseSession session)
        {
            await using DbCommand command = session.Connection.CreateCommand();
            command.Transaction = session.Transaction;
            command.CommandText = "SHOW transaction_isolation";
            return (string?)await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
        }
    }
}
