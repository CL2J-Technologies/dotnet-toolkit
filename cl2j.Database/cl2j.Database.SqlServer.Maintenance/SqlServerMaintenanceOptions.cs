namespace cl2j.Database.SqlServer.Maintenance
{
    /// <summary>
    ///     How one database is maintained. The values are checked when the host starts.
    /// </summary>
    public sealed class SqlServerMaintenanceOptions
    {
        /// <summary>
        ///     The connection string of the database to maintain. Required. The login is usually not
        ///     the one of the application: it needs the role <c>db_ddladmin</c> and the right
        ///     <c>VIEW DATABASE STATE</c>.
        /// </summary>
        public string ConnectionString { get; set; } = string.Empty;

        /// <summary>
        ///     How long a pass may run. Nothing starts after it, and the statement running at that
        ///     moment is cancelled.
        /// </summary>
        public TimeSpan TimeBudget { get; set; } = TimeSpan.FromMinutes(25);

        /// <summary>
        ///     <c>true</c> to measure and report, and change nothing.
        /// </summary>
        public bool DryRun { get; set; }

        /// <summary>
        ///     The number of modified rows under which a statistic is left as it is. Both this and
        ///     <see cref="StatisticsMinModifiedPercent"/> must be reached.
        /// </summary>
        public long StatisticsMinModifications { get; set; } = 1000;

        /// <summary>
        ///     The percentage of modified rows under which a statistic is left as it is.
        /// </summary>
        public int StatisticsMinModifiedPercent { get; set; } = 1;

        /// <summary>
        ///     The statistics of a table up to this size read every row; a larger table is sampled,
        ///     at the rate the server chooses.
        /// </summary>
        public int StatisticsFullScanMaxSizeMB { get; set; } = 128;

        /// <summary>
        ///     Indexes of fewer pages (of 8 KB) are ignored.
        /// </summary>
        public long IndexMinPages { get; set; } = 1000;

        /// <summary>
        ///     An index whose pages are filled below this percentage is rebuilt. The limit is lowered
        ///     for an index that cannot reach <see cref="IndexFillFactor"/>: one with a lower fill factor
        ///     of its own, with wide rows, or with rows of very different sizes. It is never raised.
        /// </summary>
        public int IndexMinFullnessPercent { get; set; } = 75;

        /// <summary>
        ///     The fill factor of the rebuild of an index that has none of its own.
        /// </summary>
        public int IndexFillFactor { get; set; } = 90;

        /// <summary>
        ///     A larger index is reported and not rebuilt.
        /// </summary>
        public int IndexMaxSizeMB { get; set; } = 1024;

        /// <summary>
        ///     The rate a rebuild is expected to run at, to tell whether it fits in the time left.
        ///     Adjust it from the durations of the reports.
        /// </summary>
        public int IndexRebuildMBPerMinute { get; set; } = 60;

        /// <summary>
        ///     How long a rebuild waits for the lock it needs before it gives up.
        /// </summary>
        public TimeSpan IndexLockWait { get; set; } = TimeSpan.FromMinutes(5);

        /// <summary>
        ///     <c>true</c> to rebuild offline on an edition without online rebuilds (Standard,
        ///     Express). An offline rebuild blocks the table while it runs and while it waits.
        /// </summary>
        public bool AllowOfflineRebuild { get; set; }
    }
}
