using cl2j.Database.IntegrationTests;
using Xunit;

namespace cl2j.Database.MySql.IntegrationTests
{
    /// <summary>MySQL's run of the shared <see cref="KeyCharacterTestsBase"/>.</summary>
    [Collection(MySqlTestGroup.Name)]
    public class KeyCharacterTests(MySqlFixture fixture) : KeyCharacterTestsBase(fixture)
    {
        //The default collation of MySQL 8 ignores accents.
        protected override bool CollationMayHoldEqual => true;
    }
}
