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

    internal sealed record IndexFacts(IndexSize Index, double FullnessPercent, double AverageRowBytes, double SmallestRowBytes = 0, double LargestRowBytes = 0);

    //A table the login lacks the rights on. Pages are those of the table.
    internal sealed record RefusedTable(string Schema, string Table, long Pages);

    //What the login may do on the database, and what the database is.
    internal sealed record Rights(IReadOnlyList<RefusedTable> Refused, int Tables, bool SeesEveryTable, bool CanReadState, int EngineEdition, bool ReadOnly)
    {
        //Enterprise and Developer, Azure SQL Database, Azure SQL Managed Instance.
        public bool HasOnlineRebuild => EngineEdition is 3 or 5 or 8;

        public bool Permits(string schema, string table) => !Refused.Any(t => t.Schema == schema && t.Table == table);
    }
}
