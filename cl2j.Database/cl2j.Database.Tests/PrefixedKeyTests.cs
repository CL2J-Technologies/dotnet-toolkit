using System.Text.RegularExpressions;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Configuration;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;
using cl2j.Database.Exceptions;
using cl2j.Database.Keys;
using cl2j.Database.SqlServer;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     A string key made of a prefix and 32 hexadecimal digits, declared three ways: a
    ///     <see cref="PrefixedStringKeyGenerator"/> given to <c>Generated</c>, <c>Prefixed</c> in code, and
    ///     <c>KeyPrefix</c> on <c>[Column]</c>. The digits come in time order, or at random as 6.x made them.
    /// </summary>
    public partial class PrefixedKeyTests
    {
        private static readonly Regex Shape = ShapeOf();

        [GeneratedRegex("^[0-9a-f]{32}$")]
        private static partial Regex ShapeOf();

        private static TableDescriptor Describe(Type type) => TableDescriptorFactory.Create(type, TestProviders.SqlServerBuilder().DatabaseFormatter);

        private static ColumnDescriptor Key(Type type) => Describe(type).Keys.Single();

        private static ColumnDescriptor DescribeKey<T>(Action<IDatabaseBuilder> configure) where T : class
        {
            var services = new ServiceCollection();
            configure(services.AddSqlServerDatabase(o => o.ConnectionString = "Server=localhost;Database=Test"));
            using var provider = services.BuildServiceProvider();
            return TableDescriptorFactory.Create(typeof(T), provider.GetRequiredService<ICommandBuilder>().DatabaseFormatter).Keys.Single();
        }

        private static string Made(ColumnDescriptor key) => (string)key.KeyGenerator!.NewKey(key);

        //What follows "Type.Property: ", so that a declaration on an attribute and one in code can be compared.
        private static string Reason(string message) => message[(message.IndexOf(": ", StringComparison.Ordinal) + 2)..];

        #region The generator

        [Fact]
        public void A_generator_without_an_ordering_is_time_ordered()
        {
            var generator = new PrefixedStringKeyGenerator("ord_");

            Assert.Equal("ord_", generator.Prefix);
            Assert.Equal(KeyOrdering.TimeOrdered, generator.Ordering);
        }

        [Fact]
        public void A_time_ordered_key_is_the_prefix_and_the_digits_of_a_version_7_Guid_in_the_order_they_were_made()
        {
            var column = Key(typeof(PkTimeRow));
            var generator = new PrefixedStringKeyGenerator("ord_", KeyOrdering.TimeOrdered);

            var keys = new List<string>();
            for (var i = 0; i < 5; i++)
            {
                keys.Add(generator.NewKey(column));
                Thread.Sleep(2);
            }

            Assert.All(keys, key =>
            {
                Assert.StartsWith("ord_", key, StringComparison.Ordinal);
                Assert.Matches(Shape, key["ord_".Length..]);
                Assert.Equal(7, Guid.ParseExact(key["ord_".Length..], "N").Version);
            });
            Assert.Equal(keys.OrderBy(k => k, StringComparer.Ordinal), keys);
        }

        [Fact]
        public void A_random_key_has_the_shape_of_a_6x_key_the_prefix_and_the_32_digits_of_a_random_Guid()
        {
            var column = Key(typeof(PkRandomRow));
            var generator = new PrefixedStringKeyGenerator("ord_", KeyOrdering.Random);

            var keys = Enumerable.Range(0, 50).Select(_ => generator.NewKey(column)).ToList();

            Assert.Equal(KeyOrdering.Random, generator.Ordering);
            Assert.All(keys, key =>
            {
                Assert.Equal("ord_".Length + 32, key.Length);
                Assert.StartsWith("ord_", key, StringComparison.Ordinal);
                Assert.Matches(Shape, key["ord_".Length..]);
                Assert.Equal(4, Guid.ParseExact(key["ord_".Length..], "N").Version);
            });
            Assert.Equal(keys.Count, keys.Distinct(StringComparer.Ordinal).Count());
        }

        [Fact]
        public void A_prefix_may_be_empty_and_the_key_is_then_32_digits()
        {
            var column = Key(typeof(PkTimeRow));

            Assert.Equal(32, new PrefixedStringKeyGenerator(string.Empty).NewKey(column).Length);
            Assert.Equal(32, new PrefixedStringKeyGenerator(string.Empty, KeyOrdering.Random).NewKey(column).Length);
        }

        [Fact]
        public void A_generator_without_a_prefix_or_with_an_ordering_that_is_not_defined_is_refused()
        {
            Assert.Throws<ArgumentNullException>(() => new PrefixedStringKeyGenerator(null!));
            Assert.Throws<ArgumentOutOfRangeException>(() => new PrefixedStringKeyGenerator("ord_", (KeyOrdering)9));
        }

        #endregion

        #region On the attribute

        [Fact]
        public void KeyPrefix_makes_the_column_a_generated_key_with_time_ordered_digits_by_default()
        {
            var key = Key(typeof(PkTimeRow));

            Assert.Equal(KeySource.Generator, key.KeySource);
            var generator = Assert.IsType<PrefixedStringKeyGenerator>(key.KeyGenerator);
            Assert.Equal("ord_", generator.Prefix);
            Assert.Equal(KeyOrdering.TimeOrdered, generator.Ordering);
            Assert.Equal(7, Guid.ParseExact(Made(key)["ord_".Length..], "N").Version);
        }

        [Fact]
        public void KeyOrdering_Random_gives_a_random_key()
        {
            var key = Key(typeof(PkRandomRow));

            Assert.Equal(KeySource.Generator, key.KeySource);
            Assert.Equal(KeyOrdering.Random, Assert.IsType<PrefixedStringKeyGenerator>(key.KeyGenerator).Ordering);
            Assert.Equal(4, Guid.ParseExact(Made(key)["ord_".Length..], "N").Version);
        }

        [Fact]
        public void The_resolved_attribute_keeps_the_prefix_and_the_ordering()
        {
            var attribute = Key(typeof(PkRandomRow)).ResolvedAttribute;

            Assert.Equal("ord_", attribute.KeyPrefix);
            Assert.Equal(KeyOrdering.Random, attribute.KeyOrdering);
        }

        [Fact]
        public void A_prefix_may_be_empty_on_the_attribute()
        {
            var key = Key(typeof(PkEmptyPrefixRow));

            Assert.Equal(KeySource.Generator, key.KeySource);
            Assert.Equal(32, Made(key).Length);
        }

        [Fact]
        public void A_key_the_caller_supplies_keeps_the_prefix_for_NewKey()
        {
            var key = Key(typeof(PkCallerRow));

            Assert.Equal(KeySource.Caller, key.KeySource);
            Assert.StartsWith("cus_", Made(key), StringComparison.Ordinal);
        }

        [Fact]
        public void A_column_with_no_prefix_is_described_as_before()
        {
            var key = Key(typeof(PkPlainRow));

            Assert.Equal(KeySource.Caller, key.KeySource);
            Assert.Null(key.KeyGenerator);
            Assert.Null(key.ColumnAttribute.KeyPrefix);
        }

        [Theory]
        [InlineData(typeof(PkWithGeneratorRow), "KeyPrefix", "KeyGenerator")]
        [InlineData(typeof(PkServerRow), "KeyPrefix", "server")]
        [InlineData(typeof(PkIntRow), "PrefixedStringKeyGenerator", "Int32")]
        [InlineData(typeof(PkOrderingOnlyRow), "KeyOrdering", "KeyPrefix")]
        [InlineData(typeof(PkUndefinedOrderingRow), "KeyOrdering", "9")]
        public void A_prefix_that_cannot_serve_the_key_is_refused_and_named(Type type, string what, string reason)
        {
            var exception = Assert.Throws<DatabaseException>(() => Describe(type));

            Assert.Contains(type.Name + ".Id", exception.Message, StringComparison.Ordinal);
            Assert.Contains(what, exception.Message, StringComparison.Ordinal);
            Assert.Contains(reason, exception.Message, StringComparison.Ordinal);
        }

        #endregion

        #region In code

        [Fact]
        public void Prefixed_gives_a_time_ordered_key_by_default()
        {
            var key = DescribeKey<PkPlainRow>(b => b.Entity<PkPlainRow>(e => e.Key(r => r.Id).Prefixed("cod_")));

            Assert.Equal(KeySource.Generator, key.KeySource);
            var generator = Assert.IsType<PrefixedStringKeyGenerator>(key.KeyGenerator);
            Assert.Equal("cod_", generator.Prefix);
            Assert.Equal(KeyOrdering.TimeOrdered, generator.Ordering);
        }

        [Fact]
        public void Prefixed_may_give_a_random_key()
        {
            var key = DescribeKey<PkPlainRow>(b => b.Entity<PkPlainRow>(e => e.Key(r => r.Id).Prefixed("cod_", KeyOrdering.Random)));

            Assert.Equal(KeyOrdering.Random, Assert.IsType<PrefixedStringKeyGenerator>(key.KeyGenerator).Ordering);
            Assert.Matches(Shape, Made(key)["cod_".Length..]);
        }

        [Fact]
        public void Prefixed_may_be_followed_by_a_source_and_refuses_a_prefix_that_is_null()
        {
            var key = DescribeKey<PkPlainRow>(b => b.Entity<PkPlainRow>(e => e.Key(r => r.Id).Prefixed("cod_").FromCaller()));

            Assert.Equal(KeySource.Caller, key.KeySource);
            Assert.StartsWith("cod_", Made(key), StringComparison.Ordinal);
            Assert.Throws<ArgumentNullException>(() => DescribeKey<PkPlainRow>(b => b.Entity<PkPlainRow>(e => e.Key(r => r.Id).Prefixed(null!))));
        }

        [Fact]
        public void A_prefix_given_in_code_replaces_the_declaration_of_the_attribute()
        {
            var replaced = DescribeKey<PkTimeRow>(b => b.Entity<PkTimeRow>(e => e.Key(r => r.Id).Prefixed("new_", KeyOrdering.Random)));
            var caller = DescribeKey<PkTimeRow>(b => b.Entity<PkTimeRow>(e => e.Key(r => r.Id).FromCaller()));

            var generator = Assert.IsType<PrefixedStringKeyGenerator>(replaced.KeyGenerator);
            Assert.Equal("new_", generator.Prefix);
            Assert.Equal(KeyOrdering.Random, generator.Ordering);
            Assert.Null(replaced.ColumnAttribute.KeyPrefix);
            //Code's source replaces the whole declaration: the prefix of the attribute goes.
            Assert.Equal(KeySource.Caller, caller.KeySource);
            Assert.Null(caller.KeyGenerator);
            Assert.Null(caller.ColumnAttribute.KeyPrefix);
        }

        [Fact]
        public void A_key_given_in_code_without_a_source_keeps_the_prefix_of_the_attribute()
        {
            var key = DescribeKey<PkRandomRow>(b => b.Entity<PkRandomRow>(e => e.Key(r => r.Id)));

            var generator = Assert.IsType<PrefixedStringKeyGenerator>(key.KeyGenerator);
            Assert.Equal("ord_", generator.Prefix);
            Assert.Equal(KeyOrdering.Random, generator.Ordering);
        }

        #endregion

        #region The length

        [Fact]
        public void A_key_that_fills_the_length_is_accepted_and_a_length_of_none_is_not_checked()
        {
            Assert.Equal(KeySource.Generator, Key(typeof(PkExactRow)).KeySource);
            Assert.Equal(KeySource.Generator, Key(typeof(PkNoLengthRow)).KeySource);
            Assert.Equal(KeySource.Generator, DescribeKey<PkPlainRow>(b => b.Entity<PkPlainRow>(e => e.Key(r => r.Id).Prefixed("12345678"))).KeySource);
        }

        [Fact]
        public void A_prefix_and_digits_that_do_not_fit_the_length_are_refused_when_the_table_is_described_whatever_the_declaration()
        {
            var attribute = Assert.Throws<DatabaseException>(() => Describe(typeof(PkTooLongRow)));
            var code = Assert.Throws<DatabaseException>(() => DescribeKey<PkPlainRow>(b => b.Entity<PkPlainRow>(e => e.Key(r => r.Id).Prefixed("123456789"))));
            var generator = Assert.Throws<DatabaseException>(() => DescribeKey<PkPlainRow>(b => b.Entity<PkPlainRow>(e => e.Key(r => r.Id).Generated(new PrefixedStringKeyGenerator("123456789", KeyOrdering.Random)))));

            Assert.Contains("PkTooLongRow.Id", attribute.Message, StringComparison.Ordinal);
            Assert.Contains("PkPlainRow.Id", code.Message, StringComparison.Ordinal);
            Assert.Contains("41", attribute.Message, StringComparison.Ordinal);
            Assert.Contains("Length", attribute.Message, StringComparison.Ordinal);
            //One message, whoever declared the prefix.
            Assert.Equal(Reason(attribute.Message), Reason(code.Message));
            Assert.Equal(Reason(attribute.Message), Reason(generator.Message));
        }

        #endregion

        #region Entities

        [Table("PkTime")]
        private sealed class PkTimeRow
        {
            [Column(Name = "Id", KeyPrefix = "ord_", Length = 40)]
            public string Id { get; set; } = null!;
        }

        [Table("PkRandom")]
        private sealed class PkRandomRow
        {
            [Column(Name = "Id", KeyPrefix = "ord_", KeyOrdering = KeyOrdering.Random, Length = 40)]
            public string Id { get; set; } = null!;
        }

        [Table("PkEmpty")]
        private sealed class PkEmptyPrefixRow
        {
            [Column(Name = "Id", KeyPrefix = "", Length = 32)]
            public string Id { get; set; } = null!;
        }

        [Table("PkCaller")]
        private sealed class PkCallerRow
        {
            [Column(Name = "Id", KeyPrefix = "cus_", KeySource = KeySource.Caller, Length = 40)]
            public string Id { get; set; } = null!;
        }

        [Table("PkPlain")]
        private sealed class PkPlainRow
        {
            [Column(Name = "Id", IsKey = true, KeySource = KeySource.Caller, Length = 40)]
            public string Id { get; set; } = null!;
        }

        [Table("PkWithGenerator")]
        private sealed class PkWithGeneratorRow
        {
            [Column(Name = "Id", KeyPrefix = "ord_", KeyGenerator = typeof(GuidV7KeyGenerator), Length = 40)]
            public string Id { get; set; } = null!;
        }

        [Table("PkServer")]
        private sealed class PkServerRow
        {
            [Column(Name = "Id", KeyPrefix = "ord_", KeySource = KeySource.Server, Length = 40)]
            public string Id { get; set; } = null!;
        }

        [Table("PkInt")]
        private sealed class PkIntRow
        {
            [Column(Name = "Id", KeyPrefix = "ord_")]
            public int Id { get; set; }
        }

        [Table("PkOrderingOnly")]
        private sealed class PkOrderingOnlyRow
        {
            [Column(Name = "Id", IsKey = true, KeyOrdering = KeyOrdering.Random, Length = 40)]
            public string Id { get; set; } = null!;
        }

        [Table("PkUndefinedOrdering")]
        private sealed class PkUndefinedOrderingRow
        {
            [Column(Name = "Id", KeyPrefix = "ord_", KeyOrdering = (KeyOrdering)9, Length = 40)]
            public string Id { get; set; } = null!;
        }

        [Table("PkExact")]
        private sealed class PkExactRow
        {
            [Column(Name = "Id", KeyPrefix = "12345678", Length = 40)]
            public string Id { get; set; } = null!;
        }

        [Table("PkNoLength")]
        private sealed class PkNoLengthRow
        {
            [Column(Name = "Id", KeyPrefix = "a_very_long_prefix_that_has_no_length_to_fit_")]
            public string Id { get; set; } = null!;
        }

        [Table("PkTooLong")]
        private sealed class PkTooLongRow
        {
            [Column(Name = "Id", KeyPrefix = "123456789", Length = 40)]
            public string Id { get; set; } = null!;
        }

        #endregion
    }
}
