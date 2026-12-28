using System.Text.RegularExpressions;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     Raw SQL in the shared tests is written once, with SQL Server's <c>[Name]</c> quoting,
    ///     and passed through here to take the provider's quoting. <c>[Schema].[Name]</c> works
    ///     too: each bracketed part is rewritten on its own.
    ///
    ///     <para>
    ///     The quoting comes from the provider's own formatter
    ///     (<c>ICommandBuilder.DatabaseFormatter.FormatColumnName</c>), the one the library uses
    ///     to build its statements, so a test that compares the library's output with an expected
    ///     string and a test that hand-writes a statement both agree with the provider by
    ///     construction. For SQL Server it is the identity.
    ///     </para>
    ///
    ///     <para>
    ///     Test code only. It rewrites every bracketed word, including one inside a string
    ///     literal, which the tests never contain.
    ///     </para>
    /// </summary>
    public static partial class TestSql
    {
        [GeneratedRegex(@"\[([^\[\]]+)\]")]
        private static partial Regex Bracketed();

        /// <summary>
        ///     Rewrites <c>[Name]</c> in <paramref name="sql"/> to the quoting of the provider
        ///     behind <paramref name="fixture"/>.
        /// </summary>
        public static string Quote(IDatabaseFixture fixture, string sql)
        {
            var formatter = fixture.CommandBuilder.DatabaseFormatter;
            return Bracketed().Replace(sql, match => formatter.FormatColumnName(match.Groups[1].Value));
        }

        /// <summary>
        ///     <see cref="Quote(IDatabaseFixture, string)"/> for the tests that await it, those that go
        ///     through <c>IDatabase</c> and have no connection of their own.
        /// </summary>
        public static Task<string> QuoteAsync(IDatabaseFixture fixture, string sql)
            => Task.FromResult(Quote(fixture, sql));
    }
}
