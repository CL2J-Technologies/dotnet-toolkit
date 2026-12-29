using cl2j.Database.IntegrationTests;
using Xunit;

namespace cl2j.Database.MySql.IntegrationTests
{
    /// <summary>MySQL's run of the shared <see cref="UpsertConcurrencyTestsBase"/>.</summary>
    [Collection(MySqlTestGroup.Name)]
    public class UpsertConcurrencyTests(MySqlFixture fixture) : UpsertConcurrencyTestsBase(fixture)
    {
        protected override bool OtherMatch => false;
    }
}
