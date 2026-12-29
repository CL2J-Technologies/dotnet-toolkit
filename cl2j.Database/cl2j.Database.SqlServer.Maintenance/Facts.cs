namespace cl2j.Database.SqlServer.Maintenance
{
    //A page is 8 KB, so 128 pages make one MB.
    internal static class Pages
    {
        public static double ToMB(long pages) => pages / 128.0;
    }

    //Pages are those of the table. NoRecompute is kept as it is on the server: an update without it
    //would turn the automatic update of the statistic back on.
    internal sealed record StatisticFacts(string Schema, string Table, string Name, long Rows, long Modifications, long Pages, bool NoRecompute = false);

    //FillFactor 0: none of its own.
    internal sealed record IndexSize(string Schema, string Table, string Name, long Pages, int FillFactor);

    internal sealed record IndexFacts(IndexSize Index, double FullnessPercent, double AverageRowBytes);
}
