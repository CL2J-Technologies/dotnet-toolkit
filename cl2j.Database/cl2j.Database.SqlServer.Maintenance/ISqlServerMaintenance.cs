namespace cl2j.Database.SqlServer.Maintenance
{
    /// <summary>
    ///     The maintenance of one SQL Server or Azure SQL database. The application calls it, from a
    ///     timer or a background service: nothing here runs by itself. One pass at a time runs on a
    ///     database, whichever of the two operations and whichever instance of the application.
    /// </summary>
    public interface ISqlServerMaintenance
    {
        /// <summary>
        ///     Refreshes the statistics of the user tables that were modified enough, the most
        ///     modified first, within the time budget.
        /// </summary>
        /// <param name="cancellationToken">Cancels the pass.</param>
        /// <returns>What was done, and what was not.</returns>
        Task<MaintenanceReport> UpdateStatistics(CancellationToken cancellationToken = default);

        /// <summary>
        ///     Rebuilds the half-empty indexes of the user tables, the emptiest first, within the time
        ///     budget.
        /// </summary>
        /// <param name="cancellationToken">Cancels the pass.</param>
        /// <returns>What was done, and what was not.</returns>
        /// <exception cref="NotSupportedException">The edition has no online rebuild and <see cref="SqlServerMaintenanceOptions.AllowOfflineRebuild"/> is not set.</exception>
        Task<MaintenanceReport> RebuildIndexes(CancellationToken cancellationToken = default);
    }
}
