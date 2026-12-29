using System.Reflection;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;
using cl2j.Database.Helpers;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     What 7.0 took off the public surface, and the shape of what it kept: a 6.x call to a removed
    ///     member fails to compile, so nothing but the reflected surface can say it is gone.
    /// </summary>
    public class RemovedSurfaceTests
    {
        [Fact]
        public void AddDatabase_is_not_an_extension_of_the_service_collection()
        {
            var methods = typeof(DatabaseExtensions).GetMethods(BindingFlags.Public | BindingFlags.Static);

            Assert.DoesNotContain(methods, m => m.Name == "AddDatabase");
        }

        [Fact]
        public void The_statement_helpers_of_the_command_builder_are_not_public()
        {
            Assert.False(typeof(CommandBuilderHelpers).IsVisible);
        }

        [Fact]
        public void The_json_write_options_and_the_type_constants_are_not_public()
        {
            Assert.False(typeof(TableOperations).IsVisible);
            Assert.False(typeof(JsonColumnText).IsVisible);
            Assert.False(typeof(Types).IsVisible);
        }

        [Fact]
        public void The_reflection_helpers_of_the_descriptors_are_not_public()
        {
            Assert.False(typeof(DescriptorsHelpers).IsVisible);
        }

        [Fact]
        public void The_value_conversions_the_generated_readers_call_stay_public()
        {
            //Generated readers are compiled into the consumer's assembly: every conversion the generator
            //emits must be reachable from there.
            var emitted = new[] { "ToDateOnly", "ToDateTime", "ToTimeOnly", "ToChar", "ToByte", "ToSingle", "ToGuid", "ToDateTimeOffset", "Json", "Handled", "HandledNullable" };

            Assert.Equal(emitted.Order(), typeof(DbReaderValues).GetMethods(BindingFlags.Public | BindingFlags.Static).Select(m => m.Name).Distinct().Order());
        }

        public static TheoryData<string> TableCounts => new("Update", "Delete", "DeleteKey");

        [Theory]
        [MemberData(nameof(TableCounts))]
        public void A_table_update_or_delete_returns_the_row_count(string name)
        {
            var method = typeof(IDatabaseTable<>).GetMethod(name)!;

            Assert.Equal(typeof(Task<int>), method.ReturnType);
        }

        public static TheoryData<string> RawSql => new("Execute", "Query", "QuerySingle");

        [Theory]
        [MemberData(nameof(RawSql))]
        public void The_raw_sql_of_a_database_takes_a_cancellation_token_last(string name)
        {
            var parameters = typeof(IDatabase).GetMethod(name)!.GetParameters();

            Assert.Equal(typeof(CancellationToken), parameters[^1].ParameterType);
            Assert.True(parameters[^1].HasDefaultValue);
            Assert.Equal("sql", parameters[0].Name);
        }
    }
}
