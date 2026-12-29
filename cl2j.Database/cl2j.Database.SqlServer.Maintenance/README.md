# cl2j.Database.SqlServer.Maintenance

Statistics and index maintenance for SQL Server and Azure SQL Database, run by the application within a time budget:
for a database with no agent to schedule that work.

```powershell
dotnet add package cl2j.Database.SqlServer.Maintenance
```

<!-- compiled: ReadmeMaintenance1 -->
```cs
services.AddSqlServerMaintenance(o => o.ConnectionString = maintenanceConnectionString);
```

Then, from a timer or a background service, with `ISqlServerMaintenance`:

<!-- compiled: ReadmeMaintenance2 -->
```cs
var statistics = await maintenance.UpdateStatistics(cancellationToken);
var indexes = await maintenance.RebuildIndexes(cancellationToken);
```

Give it a login of its own, in the role `db_ddladmin` and with `VIEW DATABASE STATE`, and start with `DryRun`.
The [documentation](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/providers/sqlserver-maintenance.md)
covers the rights, the options, the report, and full samples for a timer function and a background service.
