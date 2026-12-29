using System.Linq.Expressions;
using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Descriptors;
using cl2j.Database.Helpers;
using cl2j.Database.Keys;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     The two lists an upsert takes as lambdas, and the columns it derives from them (#238).
    /// </summary>
    public class UpsertDescriptorTests
    {
        private sealed class Product
        {
            [Column(IsKey = true)]
            public string Id { get; set; } = string.Empty;

            public string Code { get; set; } = string.Empty;

            public int Store { get; set; }

            public string Label { get; set; } = string.Empty;

            public DateTime CreatedOn { get; set; }
        }

        private sealed class Numbered
        {
            [Column(IsKey = true, KeySource = KeySource.Server)]
            public int Id { get; set; }

            public string Code { get; set; } = string.Empty;

            public string Label { get; set; } = string.Empty;
        }

        private sealed class Line
        {
            [Column(IsKey = true)]
            public int Order { get; set; }

            [Column(IsKey = true)]
            public int Number { get; set; }

            public string Label { get; set; } = string.Empty;
        }

        private sealed class Heap
        {
            public string Code { get; set; } = string.Empty;

            public string Label { get; set; } = string.Empty;
        }

        private sealed class Taken
        {
            [Column(IsKey = true)]
            public int Id { get; set; }

            public string Code { get; set; } = string.Empty;

            [Column(Name = "cl2j_s_Code")]
            public string Other { get; set; } = string.Empty;

            [Column(Name = "cl2j_s_Id")]
            public string Another { get; set; } = string.Empty;
        }

        private static readonly ICommandBuilder Builder = TestProviders.SqlServerBuilder();

        private static TableDescriptor Describe<T>() => TableDescriptorFactory.Create(typeof(T), Builder.DatabaseFormatter);

        private static UpsertDescriptor Create<T>(string[]? match = null, string[]? insertOnly = null)
            => UpsertDescriptor.Create(Describe<T>(), match, insertOnly);

        private static IEnumerable<string> Names(IEnumerable<ColumnDescriptor> columns) => columns.Select(c => c.Name);

        [Fact]
        public void One_property_names_one_column()
            => Assert.Equal(["Code"], PropertyList.Names<Product>(x => x.Code));

        [Fact]
        public void An_anonymous_object_names_each_of_its_properties()
            => Assert.Equal(["Code", "Store"], PropertyList.Names<Product>(x => new { x.Code, x.Store }));

        [Fact]
        public void A_member_of_an_anonymous_object_names_the_property_whatever_it_is_called()
            => Assert.Equal(["Code"], PropertyList.Names<Product>(x => new { Renamed = x.Code }));

        [Fact]
        public void A_value_type_is_accepted_boxed()
            => Assert.Equal(["Store"], PropertyList.Names<Product>(x => x.Store));

        [Fact]
        public void Anything_but_properties_of_the_row_is_refused()
        {
            Expression<Func<Product, object?>>[] refused =
            [
                x => x.Code.Trim(),
                x => x.Code.Length,
                x => "Code",
                x => new { },
                x => new { x.Code, Other = 1 },
                x => x,
                x => (long)x.Store,
            ];

            Assert.All(refused, match => Assert.Equal("match", Assert.Throws<ArgumentException>(() => PropertyList.Names(match)).ParamName));
        }

        [Fact]
        public void Without_a_match_the_key_is_matched()
        {
            var upsert = Create<Product>();

            Assert.Equal(["Id"], Names(upsert.Match));
            Assert.True(upsert.MatchesKey);
        }

        [Fact]
        public void The_update_leaves_out_the_key_the_match_and_the_insert_only_columns()
        {
            var upsert = Create<Product>(match: ["Code"], insertOnly: ["CreatedOn"]);

            Assert.Equal(["Store", "Label"], Names(upsert.Update));
            Assert.Equal(["Id", "Code", "Store", "Label", "CreatedOn"], Names(upsert.Insert));
            Assert.False(upsert.MatchesKey);
            Assert.Equal("Product", upsert.Table.Name);
        }

        [Fact]
        public void The_insert_leaves_out_a_key_the_server_supplies()
            => Assert.Equal(["Code", "Label"], Names(Create<Numbered>(match: ["Code"]).Insert));

        [Fact]
        public void A_key_given_in_another_order_is_the_key()
        {
            var upsert = Create<Line>(match: ["Number", "Order"]);

            Assert.True(upsert.MatchesKey);
            Assert.Equal(["Order", "Number"], Names(upsert.Match));
        }

        [Fact]
        public void A_part_of_the_key_is_not_the_key()
            => Assert.False(Create<Line>(match: ["Order"]).MatchesKey);

        [Fact]
        public void A_column_given_twice_is_matched_once()
            => Assert.Equal(["Code"], Names(Create<Product>(match: ["Code", "Code"]).Match));

        [Fact]
        public void An_insert_only_column_that_is_also_matched_changes_nothing()
            => Assert.Equal(
                Names(Create<Product>(match: ["Code"]).Update),
                Names(Create<Product>(match: ["Code"], insertOnly: ["Code"]).Update));

        [Fact]
        public void Nothing_left_to_update_is_accepted()
            => Assert.Empty(Create<Line>(insertOnly: ["Label"]).Update);

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void A_property_that_is_not_a_column_is_refused(bool inMatch)
        {
            var refused = Assert.Throws<ArgumentException>(
                () => Create<Product>(match: inMatch ? ["Missing"] : null, insertOnly: inMatch ? null : ["Missing"]));

            Assert.Contains("Missing", refused.Message, StringComparison.Ordinal);
            Assert.Equal(inMatch ? "match" : "insertOnly", refused.ParamName);
        }

        [Fact]
        public void An_empty_match_is_refused()
            => Assert.Equal("match", Assert.Throws<ArgumentException>(() => Create<Product>(match: [])).ParamName);

        [Fact]
        public void A_type_with_no_key_and_no_match_is_refused()
            => Assert.Throws<InvalidOperationException>(() => Create<Heap>());

        [Fact]
        public void A_type_with_no_key_takes_a_match()
        {
            var upsert = Create<Heap>(match: ["Code"]);

            Assert.False(upsert.MatchesKey);
            Assert.Equal(["Label"], Names(upsert.Update));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Matching_on_a_key_the_server_supplies_is_refused(bool named)
        {
            var refused = Assert.Throws<NotSupportedException>(() => Create<Numbered>(match: named ? ["Id"] : null));

            Assert.Contains("Insert", refused.Message, StringComparison.Ordinal);
            Assert.Contains("Update", refused.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void The_search_parameter_takes_no_name_of_another_parameter()
        {
            var table = Describe<Taken>();
            var names = table.Columns.Select(c => c.ParameterName)
                .Concat(table.Columns.Select(UpsertDescriptor.SearchParameterName))
                .ToList();

            Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        }

        [Fact]
        public void A_column_the_library_did_not_describe_has_a_search_parameter_too()
            => Assert.Equal("cl2j_s_Code", UpsertDescriptor.SearchParameterName(new ColumnDescriptor { Name = "Code" }));
    }
}
