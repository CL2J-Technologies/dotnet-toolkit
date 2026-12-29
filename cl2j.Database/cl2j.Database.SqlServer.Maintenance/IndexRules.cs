namespace cl2j.Database.SqlServer.Maintenance
{
    internal static class IndexRules
    {
        private const double PageBytes = 8096;

        //The slot array takes 2 bytes a row.
        private const int SlotBytes = 2;

        //A rebuild puts whole rows on a page: wide rows leave more of it empty than the fill factor asks.
        public static double ReachableFullness(double averageRowBytes, int fillFactor)
        {
            var row = averageRowBytes + SlotBytes;
            var rows = Math.Max(1, Math.Floor(PageBytes * fillFactor / 100 / row));
            return Math.Min(rows * row / PageBytes * 100, fillFactor);
        }

        public static bool IsDue(IndexFacts index, SqlServerMaintenanceOptions options)
            => index.FullnessPercent < options.IndexMinFullnessPercent * Reachable(index, options) / options.IndexFillFactor;

        public static bool IsTooLarge(IndexSize index, SqlServerMaintenanceOptions options)
            => Pages.ToMB(index.Pages) > options.IndexMaxSizeMB;

        public static TimeSpan Estimate(IndexSize index, SqlServerMaintenanceOptions options)
            => TimeSpan.FromMinutes(Pages.ToMB(index.Pages) / options.IndexRebuildMBPerMinute) + options.IndexLockWait;

        //Measuring may stop before the last index. An order that changes with the day keeps a pass
        //from always leaving out the same ones.
        public static IReadOnlyList<IndexSize> MeasuringOrder(IReadOnlyList<IndexSize> indexes, DateOnly day)
        {
            IndexSize[] ordered = [.. indexes.OrderBy(i => i.Schema, StringComparer.Ordinal)
                .ThenBy(i => i.Table, StringComparer.Ordinal)
                .ThenBy(i => i.Name, StringComparer.Ordinal)];
            new Random(day.DayNumber).Shuffle(ordered);
            return ordered;
        }

        public static IReadOnlyList<IndexFacts> RebuildOrder(IEnumerable<IndexFacts> due, SqlServerMaintenanceOptions options)
            => [.. due.OrderBy(i => i.FullnessPercent / Reachable(i, options))
                .ThenBy(i => i.Index.Schema, StringComparer.Ordinal)
                .ThenBy(i => i.Index.Table, StringComparer.Ordinal)
                .ThenBy(i => i.Index.Name, StringComparer.Ordinal)];

        private static double Reachable(IndexFacts index, SqlServerMaintenanceOptions options)
            => ReachableFullness(index.AverageRowBytes, index.Index.FillFactor > 0 ? index.Index.FillFactor : options.IndexFillFactor);
    }
}
