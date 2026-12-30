using cl2j.Database.IntegrationTests;
using Xunit;

namespace cl2j.Database.PostgreSql.IntegrationTests
{
    /// <summary>PostgreSQL's run of the shared <see cref="UpsertTestsBase"/>.</summary>
    [Collection(PostgreSqlGroup.Name)]
    public class UpsertTests(PostgreSqlFixture fixture) : UpsertTestsBase(fixture)
    {
        //Text is compared with case unless a column says otherwise.
        protected override bool IgnoresCase => false;

        //The first error ends the transaction: only a rollback is accepted after it.
        protected override bool TransactionSurvivesAnError => false;
    }
}
