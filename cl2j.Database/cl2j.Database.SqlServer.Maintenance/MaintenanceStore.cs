using System.Globalization;
using cl2j.Database.Databases;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace cl2j.Database.SqlServer.Maintenance
{
    //All the SQL of the package. Every name it puts in a statement is quoted.
    //What a pass asks of the database.
    internal interface IMaintenanceStore
    {
        Task<IAsyncDisposable?> TryLock(CancellationToken cancellationToken);
        Task<Rights> GetRights(CancellationToken cancellationToken);
        Task<IReadOnlyList<StatisticFacts>> GetStatistics(CancellationToken cancellationToken);
        Task<IReadOnlyList<IndexSize>> GetIndexes(long minPages, CancellationToken cancellationToken);
        Task<IndexFacts?> Measure(IndexSize index, CancellationToken cancellationToken);
        Task UpdateStatistic(StatisticFacts statistic, bool fullScan, CancellationToken cancellationToken);
        Task RebuildIndex(IndexSize index, int fillFactor, bool online, TimeSpan lockWait, CancellationToken cancellationToken);
    }

    internal sealed class MaintenanceStore(string connectionString, TimeSpan commandTimeout, ILogger logger) : IMaintenanceStore
    {
        private const string LockResource = "cl2j.Database.SqlServer.Maintenance";

        //The tables a pass maintains.
        private const string UserTables = "t.is_ms_shipped = 0 AND t.is_memory_optimized = 0 AND t.is_external = 0";

        private const string TableName = "SCHEMA_NAME(t.schema_id) AS [Schema], t.name AS [Table]";

        private readonly SqlServerDatabase database = Create(connectionString, commandTimeout, logger);

        //An application lock of the database, held by a session that stays open until it is released.
        //null: another pass holds it.
        public async Task<IAsyncDisposable?> TryLock(CancellationToken cancellationToken)
        {
            var session = await database.OpenSession(cancellationToken);
            var taken = false;
            try
            {
                var row = await session.QuerySingle<LockRow>(
                    "DECLARE @result int; EXEC @result = sp_getapplock @Resource = @Resource, @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = 0; SELECT @result AS Result",
                    new { Resource = LockResource }, cancellationToken);
                taken = row!.Result >= 0;
                return taken ? new Lock(session, logger) : null;
            }
            finally
            {
                if (!taken)
                    await session.DisposeAsync();
            }
        }

        //Asked before anything else: without a right, the server answers some questions with nothing
        //and no error, which would read as nothing to do.
        public async Task<Rights> GetRights(CancellationToken cancellationToken)
        {
            var login = (await database.QuerySingle<LoginRow>(
                """
                SELECT
                    CAST(CASE WHEN IS_ROLEMEMBER('db_ddladmin') = 1 OR IS_ROLEMEMBER('db_owner') = 1
                        OR HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'VIEW DEFINITION') = 1 THEN 1 ELSE 0 END AS bit) AS SeesEveryTable,
                    CAST(CASE WHEN HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'VIEW DATABASE STATE') = 1
                        OR HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'VIEW DATABASE PERFORMANCE STATE') = 1 THEN 1 ELSE 0 END AS bit) AS CanReadState,
                    CAST(SERVERPROPERTY('EngineEdition') AS int) AS EngineEdition,
                    CAST(CASE WHEN DATABASEPROPERTYEX(DB_NAME(), 'Updateability') = 'READ_ONLY' THEN 1 ELSE 0 END AS bit) AS ReadOnly
                """, cancellationToken: cancellationToken))!;

            //db_ddladmin reads the properties of the statistics without SELECT.
            var tables = await database.Query<TableRow>(
                $"""
                SELECT {TableName},
                    ISNULL((SELECT SUM(a.used_pages) FROM sys.partitions p JOIN sys.allocation_units a ON a.container_id = p.partition_id
                        WHERE p.object_id = t.object_id AND p.index_id IN (0, 1)), 0) AS Pages,
                    CAST(CASE WHEN HAS_PERMS_BY_NAME(QUOTENAME(SCHEMA_NAME(t.schema_id)) + '.' + QUOTENAME(t.name), 'OBJECT', 'ALTER') = 1
                        AND (IS_ROLEMEMBER('db_ddladmin') = 1
                            OR HAS_PERMS_BY_NAME(QUOTENAME(SCHEMA_NAME(t.schema_id)) + '.' + QUOTENAME(t.name), 'OBJECT', 'SELECT') = 1)
                        THEN 1 ELSE 0 END AS bit) AS Permitted
                FROM sys.tables t
                WHERE {UserTables}
                ORDER BY 1, 2
                """, cancellationToken: cancellationToken);

            return new Rights(
                [.. tables.Where(t => !t.Permitted).Select(t => new RefusedTable(t.Schema, t.Table, t.Pages))],
                tables.Count, login.SeesEveryTable, login.CanReadState, login.EngineEdition, login.ReadOnly);
        }

        //A statistic never built has no counter, one of a columnstore or of a disabled index cannot be
        //updated, and a table whose clustered index is disabled cannot be read at all.
        public async Task<IReadOnlyList<StatisticFacts>> GetStatistics(CancellationToken cancellationToken)
            => [.. (await database.Query<StatisticRow>(
                $"""
                SELECT {TableName}, s.name AS Name, p.rows AS [Rows], p.modification_counter AS Modifications,
                    ISNULL((SELECT SUM(a.used_pages) FROM sys.partitions pa JOIN sys.allocation_units a ON a.container_id = pa.partition_id
                        WHERE pa.object_id = t.object_id AND pa.index_id IN (0, 1)), 0) AS Pages,
                    s.no_recompute AS NoRecompute
                FROM sys.tables t
                JOIN sys.stats s ON s.object_id = t.object_id
                CROSS APPLY sys.dm_db_stats_properties(s.object_id, s.stats_id) p
                WHERE {UserTables} AND p.modification_counter IS NOT NULL
                    AND NOT EXISTS (SELECT 1 FROM sys.indexes i WHERE i.object_id = s.object_id AND i.index_id = s.stats_id
                        AND (i.type IN (5, 6) OR i.is_disabled = 1 OR i.is_hypothetical = 1))
                    AND NOT EXISTS (SELECT 1 FROM sys.indexes i WHERE i.object_id = s.object_id AND i.type = 1 AND i.is_disabled = 1)
                """, cancellationToken: cancellationToken))
                .Select(s => new StatisticFacts(s.Schema, s.Table, s.Name, s.Rows, s.Modifications, s.Pages, s.NoRecompute))];

        //Rowstore indexes alone: heaps, columnstore, XML and spatial indexes are of other types.
        public async Task<IReadOnlyList<IndexSize>> GetIndexes(long minPages, CancellationToken cancellationToken)
            => [.. (await database.Query<IndexRow>(
                $"""
                SELECT {TableName}, i.name AS Name, SUM(a.used_pages) AS Pages, CAST(i.fill_factor AS int) AS [FillFactor]
                FROM sys.tables t
                JOIN sys.indexes i ON i.object_id = t.object_id
                JOIN sys.partitions p ON p.object_id = i.object_id AND p.index_id = i.index_id
                JOIN sys.allocation_units a ON a.container_id = p.partition_id AND a.type = 1
                WHERE {UserTables} AND i.type IN (1, 2) AND i.is_disabled = 0 AND i.is_hypothetical = 0
                GROUP BY t.schema_id, t.name, i.name, i.fill_factor
                HAVING SUM(a.used_pages) >= @MinPages
                """, new { MinPages = minPages }, cancellationToken))
                .Select(i => new IndexSize(i.Schema, i.Table, i.Name, i.Pages, i.FillFactor))];

        //The object and the index come from the catalog, so neither is null: a null one would make the
        //server measure everything. null: the index is gone.
        public async Task<IndexFacts?> Measure(IndexSize index, CancellationToken cancellationToken)
        {
            var row = await database.QuerySingle<MeasureRow>(
                """
                SELECT SUM(s.avg_page_space_used_in_percent * s.page_count) / SUM(s.page_count) AS FullnessPercent,
                    SUM(s.avg_record_size_in_bytes * s.page_count) / SUM(s.page_count) AS AverageRowBytes,
                    MIN(s.min_record_size_in_bytes) AS SmallestRowBytes, MAX(s.max_record_size_in_bytes) AS LargestRowBytes
                FROM sys.indexes i
                CROSS APPLY sys.dm_db_index_physical_stats(DB_ID(), i.object_id, i.index_id, NULL, 'SAMPLED') s
                WHERE i.object_id = OBJECT_ID(@Table) AND i.name = @Index AND s.index_level = 0 AND s.alloc_unit_type_desc = 'IN_ROW_DATA'
                HAVING SUM(s.page_count) > 0
                """, new { Table = Quoted(index.Schema, index.Table), Index = index.Name }, cancellationToken);

            return row is null ? null : new IndexFacts(index, row.FullnessPercent, row.AverageRowBytes, row.SmallestRowBytes, row.LargestRowBytes);
        }

        public Task UpdateStatistic(StatisticFacts statistic, bool fullScan, CancellationToken cancellationToken)
        {
            string[] options = [.. new[] { fullScan ? "FULLSCAN" : null, statistic.NoRecompute ? "NORECOMPUTE" : null }.OfType<string>()];
            var with = options.Length == 0 ? "" : " WITH " + string.Join(", ", options);

            return database.Execute($"UPDATE STATISTICS {Quoted(statistic.Schema, statistic.Table)} {Quoted(statistic.Name)}{with}", cancellationToken: cancellationToken);
        }

        public Task RebuildIndex(IndexSize index, int fillFactor, bool online, TimeSpan lockWait, CancellationToken cancellationToken)
        {
            var rebuild = string.Create(CultureInfo.InvariantCulture,
                $"ALTER INDEX {Quoted(index.Name)} ON {Quoted(index.Schema, index.Table)} REBUILD PARTITION = ALL WITH (FILLFACTOR = {fillFactor}, ");

            //Online: waits behind the readers and writers without making new ones queue, in whole
            //minutes, then gives up. 0 would mean for ever. Offline has no such wait: LOCK_TIMEOUT.
            var sql = online
                ? string.Create(CultureInfo.InvariantCulture,
                    $"{rebuild}ONLINE = ON (WAIT_AT_LOW_PRIORITY (MAX_DURATION = {Math.Max(1, (int)Math.Ceiling(lockWait.TotalMinutes))} MINUTES, ABORT_AFTER_WAIT = SELF)))")
                : string.Create(CultureInfo.InvariantCulture, $"SET LOCK_TIMEOUT {(int)lockWait.TotalMilliseconds}; {rebuild}ONLINE = OFF)");

            return database.Execute(sql, cancellationToken: cancellationToken);
        }

        private static string Quoted(string name) => "[" + name.Replace("]", "]]", StringComparison.Ordinal) + "]";

        private static string Quoted(string schema, string table) => Quoted(schema) + "." + Quoted(table);

        private static SqlServerDatabase Create(string connectionString, TimeSpan commandTimeout, ILogger logger)
        {
            var timed = new SqlConnectionStringBuilder(connectionString) { CommandTimeout = (int)Math.Ceiling(commandTimeout.TotalSeconds) }.ConnectionString;
            return new SqlServerDatabase(timed, new DatabaseOptions { ConnectionString = timed }, logger, new SqlServerCommandBuilder());
        }

        private sealed class Lock(IDatabaseSession session, ILogger logger) : IAsyncDisposable
        {
            public async ValueTask DisposeAsync()
            {
                try
                {
                    //Never the token of the pass: a connection given back to the pool keeps its lock
                    //until it is used again.
                    await session.Execute("EXEC sp_releaseapplock @Resource = @Resource, @LockOwner = 'Session'", new { Resource = LockResource }, CancellationToken.None);
                }
                catch (Exception exception)
                {
                    logger.LogWarning(exception, "The maintenance lock could not be released. Its connection is discarded.");
                    SqlConnection.ClearPool((SqlConnection)session.Connection);
                }
                finally
                {
                    await session.DisposeAsync();
                }
            }
        }

        private sealed class StatisticRow
        {
            public string Schema { get; set; } = "";
            public string Table { get; set; } = "";
            public string Name { get; set; } = "";
            public long Rows { get; set; }
            public long Modifications { get; set; }
            public long Pages { get; set; }
            public bool NoRecompute { get; set; }
        }

        private sealed class IndexRow
        {
            public string Schema { get; set; } = "";
            public string Table { get; set; } = "";
            public string Name { get; set; } = "";
            public long Pages { get; set; }
            public int FillFactor { get; set; }
        }

        private sealed class LockRow
        {
            public int Result { get; set; }
        }

        private sealed class LoginRow
        {
            public bool SeesEveryTable { get; set; }
            public bool CanReadState { get; set; }
            public int EngineEdition { get; set; }
            public bool ReadOnly { get; set; }
        }

        private sealed class TableRow
        {
            public string Schema { get; set; } = "";
            public string Table { get; set; } = "";
            public long Pages { get; set; }
            public bool Permitted { get; set; }
        }

        private sealed class MeasureRow
        {
            public double FullnessPercent { get; set; }
            public double AverageRowBytes { get; set; }
            public int SmallestRowBytes { get; set; }
            public int LargestRowBytes { get; set; }
        }
    }
}
