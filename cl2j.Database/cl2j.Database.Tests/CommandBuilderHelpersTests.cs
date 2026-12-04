using cl2j.Database.CommandBuilders;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     The statements a provider can ask <see cref="CommandBuilderHelpers"/> for by type. The
    ///     library builds its own from a descriptor, so nothing else calls these.
    /// </summary>
    public class CommandBuilderHelpersTests
    {
        private static readonly TestProviderCommandBuilder Formatter = new();

        public static TheoryData<string, string> Statements() => new()
        {
            { "CREATE TABLE", CommandBuilderHelpers.GetCreateTableStatement(typeof(Parcel), Formatter).Text },
            { "DROP TABLE", CommandBuilderHelpers.GetDropTableStatement(typeof(Parcel), Formatter).Text },
            { "INSERT INTO", CommandBuilderHelpers.GetInsertStatement(typeof(Parcel), Formatter).Text },
            { "UPDATE", CommandBuilderHelpers.GetUpdateStatement(typeof(Parcel), Formatter).Text },
            { "UPDATE", CommandBuilderHelpers.GetUpdateColumnStatement(typeof(Parcel), nameof(Parcel.Label), Formatter).Text },
            { "DELETE", CommandBuilderHelpers.GetDeleteStatement(typeof(Parcel), Formatter).Text },
            { "SELECT", CommandBuilderHelpers.GetQueryStatement(typeof(Parcel), Formatter).Text },
            { "SELECT", CommandBuilderHelpers.GetQueryStatement(typeof(Parcel), typeof(Crate), Formatter).Text },
            { "SELECT", CommandBuilderHelpers.GetQueryByKeyStatement(typeof(Parcel), Formatter).Text },
            { "SELECT", CommandBuilderHelpers.GetQueryByKeysStatement(typeof(Parcel), [1, 2], Formatter).Text },
        };

        [Theory]
        [MemberData(nameof(Statements))]
        public void A_statement_asked_for_by_type_names_the_table_of_the_type(string verb, string text)
        {
            Assert.StartsWith(verb, text.TrimStart(), StringComparison.OrdinalIgnoreCase);
            Assert.Contains(Formatter.FormatTableName("Parcels", "sales"), text);
        }
    }
}
