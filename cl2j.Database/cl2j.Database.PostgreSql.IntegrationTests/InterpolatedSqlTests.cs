using Xunit;

namespace cl2j.Database.PostgreSql.IntegrationTests
{
    /// <summary>
    ///     PostgreSQL's run of the shared <see cref="cl2j.Database.IntegrationTests.InterpolatedSqlTestsBase"/>,
    ///     and what only PostgreSQL writes: a cast right after a hole.
    /// </summary>
    [Collection(PostgreSqlGroup.Name)]
    public class InterpolatedSqlTests(PostgreSqlFixture fixture) : cl2j.Database.IntegrationTests.InterpolatedSqlTestsBase(fixture)
    {
        //A colon does not continue a parameter name: @p0::int is the parameter, cast.
        [Fact]
        public async Task A_cast_right_after_a_hole_applies_to_its_value()
        {
            var text = "5";

            var rows = await Database.Sql($"SELECT id, label, quantity FROM sql_rows WHERE quantity = {text}::int").Query<cl2j.Database.IntegrationTests.SqlRow>(Cancel);

            Assert.Equal(["b"], Ids(rows));
        }
    }
}
