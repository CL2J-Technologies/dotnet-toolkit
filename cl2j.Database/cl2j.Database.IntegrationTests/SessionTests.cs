using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     SQL Server's run of the shared <see cref="SessionTestsBase"/>. Every default in the base is
    ///     SQL Server's own value: <c>SqlTransaction.Connection</c> is <c>null</c> once the transaction
    ///     is committed or disposed, so the session's check reports it.
    /// </summary>
    [Collection(SqlServerCollection.Name)]
    public class SessionTests(SqlServerFixture fixture) : SessionTestsBase(fixture)
    {
    }
}
