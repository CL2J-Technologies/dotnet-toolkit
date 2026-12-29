using cl2j.Database.CommandBuilders;
using cl2j.Database.Descriptors;
using cl2j.Database.MySql;
using cl2j.Database.PostgreSql;
using cl2j.Database.SqlServer;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     SQL Server keeps a plan for each number of keys of an <c>IN</c> list, so its builder rounds
    ///     the list up to a fixed set of lengths by repeating the last key (issue #253). The other two
    ///     providers gained nothing from it when measured, and send the keys as given.
    /// </summary>
    public class QueryKeyPaddingTests
    {
        private static TextStatement Statement(ICommandBuilder builder, int count)
            => builder.GetQueryByKeysStatement(TableDescriptorFactory.Create(typeof(Parcel), builder.DatabaseFormatter),
                [.. Enumerable.Range(1, count).Select(i => (object)$"k{i}")]);

        private static int Sent(ICommandBuilder builder, int count) => Statement(builder, count).Parameters.Count;

        [Theory]
        [InlineData(1, 1)]
        [InlineData(16, 16)]
        [InlineData(17, 18)]
        [InlineData(32, 32)]
        [InlineData(33, 36)]
        [InlineData(500, 512)]
        [InlineData(513, 576)]
        [InlineData(1000, 1024)]
        [InlineData(1999, 2000)]
        [InlineData(2000, 2000)]
        public void SqlServer_rounds_the_number_of_keys_up(int keys, int parameters)
            => Assert.Equal(parameters, Sent(new SqlServerCommandBuilder(), keys));

        [Fact]
        public void The_last_key_is_the_one_repeated()
        {
            var statement = Statement(new SqlServerCommandBuilder(), 19);

            Assert.Equal(["k18", "k19", "k19"], statement.Parameters.Skip(17).Select(p => (string)p.Value!));
            Assert.Equal(statement.Parameters.Count, statement.Parameters.Select(p => p.Name).Distinct().Count());
        }

        [Fact]
        public void The_lengths_are_few_and_add_at_most_an_eighth()
        {
            var builder = new SqlServerCommandBuilder();
            var lengths = new HashSet<int>();

            for (var keys = 1; keys <= builder.MaxKeysPerStatement; keys++)
            {
                var sent = Sent(builder, keys);
                Assert.InRange(sent, keys, Math.Min(keys + keys / 8, builder.MaxKeysPerStatement));
                lengths.Add(sent);
            }

            Assert.Equal(72, lengths.Count);
        }

        [Theory]
        [InlineData(499, 500)]
        [InlineData(500, 500)]
        [InlineData(600, 600)]
        public void Nothing_is_added_beyond_the_limit_of_the_builder(int keys, int parameters)
            => Assert.Equal(parameters, Sent(new FewKeys(), keys));

        [Fact]
        public void No_keys_add_no_parameter()
            => Assert.Equal(0, Sent(new SqlServerCommandBuilder(), 0));

        [Fact]
        public void The_keys_must_be_given()
        {
            var builder = new SqlServerCommandBuilder();
            var table = TableDescriptorFactory.Create(typeof(Parcel), builder.DatabaseFormatter);

            Assert.Throws<ArgumentNullException>(() => builder.GetQueryByKeysStatement(table, null!));
        }

        [Theory]
        [InlineData(typeof(PostgreSqlCommandBuilder))]
        [InlineData(typeof(MySqlCommandBuilder))]
        public void The_other_providers_send_the_keys_as_given(Type builder)
            => Assert.Equal(17, Sent((ICommandBuilder)Activator.CreateInstance(builder)!, 17));

        private sealed class FewKeys : SqlServerCommandBuilder
        {
            public override int MaxKeysPerStatement => 500;
        }
    }
}
