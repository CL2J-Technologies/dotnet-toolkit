namespace cl2j.Database.SqlServer.Maintenance
{
    internal sealed class SqlServerMaintenance : ISqlServerMaintenance
    {
        public Task<MaintenanceReport> UpdateStatistics(CancellationToken cancellationToken = default) => throw new NotImplementedException();

        public Task<MaintenanceReport> RebuildIndexes(CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }
}
