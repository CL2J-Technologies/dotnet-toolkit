using cl2j.Database.DataAnnotations;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     A null member of the anonymous parameter object of raw SQL, end to end on every provider:
    ///     it is declared from the type of its property (a server cannot infer the type of an untyped
    ///     null, PostgreSQL refuses it) and compared as a null. Phase 2 of 7.0 made that declaration
    ///     for <c>Sql(...)</c> holes; this is the same path through <c>Query(sql, new { ... })</c>.
    /// </summary>
    public abstract class NullParameterTestsBase(IDatabaseFixture fixture)
    {
        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        //A row only when the parameter is null.
        private const string WhenNull = "SELECT 'y' AS found WHERE @x IS NULL";

        public static TheoryData<string, object> NullParameters => new()
        {
            { "int?", new { x = (int?)null } },
            { "long?", new { x = (long?)null } },
            { "decimal?", new { x = (decimal?)null } },
            { "bool?", new { x = (bool?)null } },
            { "DateTime?", new { x = (DateTime?)null } },
            { "DateTimeOffset?", new { x = (DateTimeOffset?)null } },
            { "Guid?", new { x = (Guid?)null } },
            { "string", new { x = (string?)null } },
            { "byte[]", new { x = (byte[]?)null } },
        };

        [Theory]
        [MemberData(nameof(NullParameters))]
        public async Task A_null_member_of_an_anonymous_object_is_sent_as_a_typed_null(string type, object parameters)
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            var rows = await session.Query<NullProbeRow>(WhenNull, parameters, Cancel);

            Assert.True(rows.Count == 1, $"A null {type} was not seen as null by the server.");
        }

        [Fact]
        public async Task A_member_with_a_value_is_not_seen_as_null()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);

            var rows = await session.Query<NullProbeRow>(WhenNull, new { x = (int?)5 }, Cancel);

            Assert.Empty(rows);
        }
    }

    [Table("null_probe")]
    public sealed class NullProbeRow
    {
        [Column(Name = "found")]
        public string Found { get; set; } = string.Empty;
    }
}
