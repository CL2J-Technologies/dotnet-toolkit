using cl2j.Database.CommandBuilders;
using cl2j.Database.Descriptors;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     A <c>null</c> where the <see cref="TableDescriptor"/> belongs, on every statement member of
    ///     <see cref="RelationalCommandBuilder"/>: the caller gets an <see cref="ArgumentNullException"/>
    ///     naming <c>table</c>, not a <see cref="NullReferenceException"/> from deep in the builder.
    /// </summary>
    public class RelationalCommandBuilderNullTableTests
    {
        public static TheoryData<string, Func<RelationalCommandBuilder, object>> Members => new()
        {
            { "GetTableExistsStatement", b => b.GetTableExistsStatement(null!) },
            { "GetDropTableStatement", b => b.GetDropTableStatement(null!) },
            { "GetCreateTableStatement", b => b.GetCreateTableStatement(null!) },
            { "GetInsertStatement", b => b.GetInsertStatement(null!) },
            { "GetUpdateStatement", b => b.GetUpdateStatement(null!) },
            { "GetUpdateColumnStatement", b => b.GetUpdateColumnStatement(null!, "Name") },
            { "GetDeleteStatement", b => b.GetDeleteStatement(null!) },
            { "GetQueryStatement", b => b.GetQueryStatement(null!) },
            { "GetQueryStatement(paramType)", b => b.GetQueryStatement(null!, typeof(Customer)) },
            { "GetQueryByKeyStatement", b => b.GetQueryByKeyStatement(null!) },
            { "GetQueryByKeysStatement", b => b.GetQueryByKeysStatement(null!, ["a"]) },
        };

        [Theory]
        [MemberData(nameof(Members))]
        public void A_null_table_is_refused_with_an_argument_null_exception(string member, Func<RelationalCommandBuilder, object> call)
        {
            var thrown = Assert.Throws<ArgumentNullException>(() => call(new TestProviderCommandBuilder()));

            Assert.Equal("table", thrown.ParamName);
            Assert.NotEmpty(member);
        }
    }
}
