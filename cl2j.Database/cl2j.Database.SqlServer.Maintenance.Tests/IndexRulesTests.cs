using Xunit;

namespace cl2j.Database.SqlServer.Maintenance.Tests
{
    public class IndexRulesTests
    {
        private readonly SqlServerMaintenanceOptions options = new() { IndexMinFullnessPercent = 75, IndexFillFactor = 90, IndexMaxSizeMB = 8, IndexRebuildMBPerMinute = 4, IndexLockWait = TimeSpan.FromMinutes(5) };

        private static IndexSize Size(string name = "i", long pages = 1000, int fillFactor = 0, string table = "t", string schema = "dbo")
            => new(schema, table, name, pages, fillFactor);

        private static IndexFacts Facts(double fullness, double rowBytes = 100, int fillFactor = 0, string name = "i")
            => new(Size(name, fillFactor: fillFactor), fullness, rowBytes);

        [Theory]
        [InlineData(100, 89, 90)]
        [InlineData(3000, 74, 74.5)]
        [InlineData(5000, 61.5, 62)]
        public void The_fullness_a_rebuild_can_reach_depends_on_the_width_of_the_rows(double rowBytes, double atLeast, double atMost)
            => Assert.InRange(IndexRules.ReachableFullness(rowBytes, 90), atLeast, atMost);

        [Fact]
        public void The_reachable_fullness_is_at_most_the_fill_factor()
        {
            //One row that takes more than the share of the fill factor still goes on its page.
            Assert.Equal(90, IndexRules.ReachableFullness(8000, 90));
            Assert.Equal(50, IndexRules.ReachableFullness(5000, 50));
        }

        [Fact]
        public void An_index_is_due_below_the_threshold_scaled_to_what_it_can_reach()
        {
            var threshold = 75 * IndexRules.ReachableFullness(100, 90) / 90;

            Assert.True(IndexRules.IsDue(Facts(threshold - 0.01), options));
            Assert.False(IndexRules.IsDue(Facts(threshold), options));
            Assert.False(IndexRules.IsDue(Facts(threshold + 0.01), options));
        }

        [Fact]
        public void An_index_with_a_fill_factor_of_its_own_is_judged_against_it()
        {
            var threshold = 75 * IndexRules.ReachableFullness(100, 70) / 90;

            Assert.True(IndexRules.IsDue(Facts(threshold - 0.01, fillFactor: 70), options));
            Assert.False(IndexRules.IsDue(Facts(threshold, fillFactor: 70), options));
            Assert.False(IndexRules.IsDue(Facts(IndexRules.ReachableFullness(100, 70), fillFactor: 70), options));
        }

        //Rows of different sizes leave room unused where a long one does not fit after short ones.
        [Theory]
        //Half of the difference of the sizes.
        [InlineData(3600, 3000, 4200, 82.5, 82.7)]
        //No more than a size between the average and the longest, when a few rows are long.
        [InlineData(288, 115, 7015, 72.3, 72.6)]
        //No more than a quarter of a page.
        [InlineData(3500, 500, 6500, 64.9, 65.1)]
        public void The_fullness_a_rebuild_can_reach_is_lower_for_rows_of_varying_width(double average, double smallest, double largest, double atLeast, double atMost)
        {
            var index = new IndexFacts(Size(), atLeast, average, smallest, largest);
            var threshold = 75 / 90.0;

            Assert.False(IndexRules.IsDue(index with { FullnessPercent = threshold * atMost }, options));
            Assert.True(IndexRules.IsDue(index with { FullnessPercent = threshold * atLeast - 0.01 }, options));
        }

        [Fact]
        public void A_fill_factor_above_that_of_the_options_does_not_raise_the_threshold()
        {
            Assert.True(IndexRules.IsDue(Facts(74.9, fillFactor: 100), options));
            Assert.False(IndexRules.IsDue(Facts(75, fillFactor: 100), options));
        }

        [Theory]
        [InlineData(3000)]
        [InlineData(5000)]
        public void A_rebuilt_index_of_wide_rows_is_not_due_again(double rowBytes)
            => Assert.False(IndexRules.IsDue(Facts(IndexRules.ReachableFullness(rowBytes, 90), rowBytes), options));

        [Theory]
        [InlineData(1023, false)]
        [InlineData(1024, false)]
        [InlineData(1025, true)]
        public void A_larger_index_than_the_limit_is_too_large(long pages, bool tooLarge)
            => Assert.Equal(tooLarge, IndexRules.IsTooLarge(Size(pages: pages), options));

        [Fact]
        public void A_rebuild_is_expected_to_take_its_size_over_the_rate_plus_one_lock_wait()
            => Assert.Equal(TimeSpan.FromMinutes(7), IndexRules.Estimate(Size(pages: 1024), options));

        [Fact]
        public void The_measuring_order_is_the_same_for_a_day_whatever_the_order_received()
        {
            var indexes = Fourteen();
            var day = new DateOnly(2027, 1, 3);

            var first = IndexRules.MeasuringOrder(indexes, day);
            var second = IndexRules.MeasuringOrder([.. indexes.Reverse()], day);

            Assert.Equal(first, second);
            Assert.Equal(indexes.OrderBy(i => i.Name, StringComparer.Ordinal), first.OrderBy(i => i.Name, StringComparer.Ordinal));
            Assert.NotEqual(first, IndexRules.MeasuringOrder(indexes, day.AddDays(7)));
        }

        [Fact]
        public void Over_weekly_passes_every_index_gets_measured_early()
        {
            var indexes = Fourteen();
            var early = new HashSet<string>(StringComparer.Ordinal);

            for (var week = 0; week < 30; week++)
                early.UnionWith(IndexRules.MeasuringOrder(indexes, new DateOnly(2027, 1, 3).AddDays(week * 7)).Take(7).Select(i => i.Name));

            Assert.Equal(14, early.Count);
        }

        [Fact]
        public void The_emptiest_against_what_they_can_reach_are_rebuilt_first()
        {
            var ordered = IndexRules.RebuildOrder(
            [
                Facts(50, name: "half"),
                Facts(45, rowBytes: 5000, name: "wide"),
                Facts(10, name: "nearly_empty"),
                Facts(45, name: "b"),
                Facts(45, name: "a")
            ], options);

            //45 % of the 62 % that wide rows can reach is fuller than 50 % of 89 %.
            Assert.Equal(["nearly_empty", "a", "b", "half", "wide"], ordered.Select(i => i.Index.Name));
        }

        private static IReadOnlyList<IndexSize> Fourteen() => [.. Enumerable.Range(0, 14).Select(n => Size($"ix{n:00}"))];
    }
}
