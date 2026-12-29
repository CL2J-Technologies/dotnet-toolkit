namespace cl2j.Database.SqlServer.Maintenance
{
    /// <summary>
    ///     What a pass did.
    /// </summary>
    /// <param name="Status">How the pass ended.</param>
    /// <param name="Operations">One entry for each statistic or index that was acted on, due or failed, and for each table left out.</param>
    /// <param name="Examined">How many statistics or indexes were looked at, those needing nothing included.</param>
    /// <param name="Duration">How long the pass ran.</param>
    public sealed record MaintenanceReport(MaintenancePassStatus Status, IReadOnlyList<MaintenanceOperation> Operations, int Examined, TimeSpan Duration);

    /// <summary>
    ///     How a pass ended.
    /// </summary>
    public enum MaintenancePassStatus
    {
        /// <summary>Everything was examined, and everything due was handled.</summary>
        Completed,

        /// <summary>The time budget stopped the pass: something waits for the next one.</summary>
        TimeBudgetReached,

        /// <summary>Another pass was running on the database: this one did nothing.</summary>
        AlreadyRunning
    }

    /// <summary>
    ///     One statistic or index of a report, or one table that the login cannot maintain.
    /// </summary>
    /// <param name="Target">What the entry is about.</param>
    /// <param name="Schema">The schema of the table.</param>
    /// <param name="Table">The table.</param>
    /// <param name="Name">The statistic or the index, <c>null</c> for a table.</param>
    /// <param name="SizeMB">The size of the index, or of the table of a statistic.</param>
    /// <param name="Measure">The percentage of modified rows of a statistic, or the fullness in percent of an index, when it is known.</param>
    /// <param name="Outcome">What happened.</param>
    /// <param name="Duration">How long the operation ran, zero when nothing ran.</param>
    /// <param name="Error">The error of a failed operation.</param>
    public sealed record MaintenanceOperation(MaintenanceTarget Target, string Schema, string Table, string? Name, double SizeMB, double? Measure, MaintenanceOutcome Outcome, TimeSpan Duration, Exception? Error);

    /// <summary>
    ///     What an entry of a report is about.
    /// </summary>
    public enum MaintenanceTarget
    {
        /// <summary>A whole table.</summary>
        Table,

        /// <summary>A statistic.</summary>
        Statistic,

        /// <summary>An index.</summary>
        Index
    }

    /// <summary>
    ///     What happened to a statistic, an index or a table.
    /// </summary>
    public enum MaintenanceOutcome
    {
        /// <summary>Refreshed or rebuilt.</summary>
        Done,

        /// <summary>Due: a dry run changes nothing.</summary>
        WouldDo,

        /// <summary>Due, and larger than <see cref="SqlServerMaintenanceOptions.IndexMaxSizeMB"/>.</summary>
        TooLarge,

        /// <summary>Due, and the time budget left no room for it.</summary>
        LeftForNextPass,

        /// <summary>The login lacks the rights on the table.</summary>
        NotPermitted,

        /// <summary>The operation failed: see the error.</summary>
        Failed
    }
}
