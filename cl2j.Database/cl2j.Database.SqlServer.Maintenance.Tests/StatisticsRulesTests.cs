using Xunit;

namespace cl2j.Database.SqlServer.Maintenance.Tests
{
    public class StatisticsRulesTests
    {
        private readonly SqlServerMaintenanceOptions options = new() { StatisticsMinModifications = 1000, StatisticsMinModifiedPercent = 10, StatisticsFullScanMaxSizeMB = 8 };

        private static StatisticFacts Statistic(long rows, long modifications, long pages = 1, string name = "s", string table = "t", string schema = "dbo")
            => new(schema, table, name, rows, modifications, pages);

        [Theory]
        [InlineData(5000, 999, false)]
        [InlineData(5000, 1000, true)]
        [InlineData(5000, 1001, true)]
        public void The_count_of_modifications_must_be_reached(long rows, long modifications, bool due)
            => Assert.Equal(due, StatisticsRules.IsDue(Statistic(rows, modifications), options));

        [Theory]
        [InlineData(100000, 9999, false)]
        [InlineData(100000, 10000, true)]
        [InlineData(100000, 10001, true)]
        public void The_percentage_of_modified_rows_must_be_reached(long rows, long modifications, bool due)
            => Assert.Equal(due, StatisticsRules.IsDue(Statistic(rows, modifications), options));

        [Theory]
        [InlineData(999, false)]
        [InlineData(1000, true)]
        public void A_statistic_built_on_no_row_is_due_by_the_count_alone(long modifications, bool due)
            => Assert.Equal(due, StatisticsRules.IsDue(Statistic(0, modifications), options));

        [Theory]
        [InlineData(1023, true)]
        [InlineData(1024, true)]
        [InlineData(1025, false)]
        public void Every_row_is_read_up_to_the_size_limit(long pages, bool fullScan)
            => Assert.Equal(fullScan, StatisticsRules.UsesFullScan(Statistic(10, 10, pages), options));

        [Fact]
        public void The_most_modified_relative_to_their_size_come_first_then_the_names()
        {
            var ordered = StatisticsRules.InOrder(
            [
                Statistic(1_000_000, 200_000, name: "large"),
                Statistic(1000, 900, name: "churned"),
                Statistic(0, 5000, name: "empty_at_build"),
                Statistic(100, 20, name: "b"),
                Statistic(100, 20, name: "a"),
                Statistic(100, 20, name: "a", table: "s"),
                Statistic(100, 20, name: "z", schema: "app")
            ]);

            Assert.Equal(["empty_at_build", "churned", "z", "a", "a", "b", "large"], ordered.Select(s => s.Name));
            Assert.Equal("s", ordered[3].Table);
        }
    }
}
