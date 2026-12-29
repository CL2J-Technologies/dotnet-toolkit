namespace cl2j.Database.SqlServer.Maintenance
{
    internal static class StatisticsRules
    {
        //Both limits. A statistic built on no row has no percentage: the count decides.
        public static bool IsDue(StatisticFacts statistic, SqlServerMaintenanceOptions options)
            => statistic.Modifications >= options.StatisticsMinModifications
               && (statistic.Rows == 0 || statistic.Modifications * 100 >= options.StatisticsMinModifiedPercent * statistic.Rows);

        public static bool UsesFullScan(StatisticFacts statistic, SqlServerMaintenanceOptions options)
            => Pages.ToMB(statistic.Pages) <= options.StatisticsFullScanMaxSizeMB;

        //The furthest from the truth first, so that a pass cut short has done the most useful ones.
        public static IReadOnlyList<StatisticFacts> InOrder(IEnumerable<StatisticFacts> due)
            => [.. due.OrderByDescending(s => (double)s.Modifications / Math.Max(s.Rows, 1))
                .ThenBy(s => s.Schema, StringComparer.Ordinal)
                .ThenBy(s => s.Table, StringComparer.Ordinal)
                .ThenBy(s => s.Name, StringComparer.Ordinal)];
    }
}
