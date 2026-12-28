# cl2j.Database.SqlServer

The SQL Server provider of [cl2j.Database](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/README.md), built on `Microsoft.Data.SqlClient` 8.

```powershell
dotnet add package cl2j.Database.SqlServer
```

<!-- compiled: ReadmeSqlServer1 -->
```cs
services.AddSqlServerDatabase(o => o.ConnectionString = connectionString);
```

The connection is encrypted and the server certificate is checked: a server with a self-signed certificate needs
`TrustServerCertificate=True` in development.

## Upgrading to 7.0

[Migrating to 7.0](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/migrating-to-7.md) covers what changes in your code: the registration, the entity calls (`db.Table<T>()`), keys, sessions in place of `DbConnection` extensions, and bulk insert.

7.0 moves from `Microsoft.Data.SqlClient` 6 to 8, and some of the driver's defaults change with it. Check in
particular `MultiSubnetFailover`, the connect timeout under a full pool, and Microsoft Entra authentication,
which now needs a package of its own. The full list, with what to set to keep the old behaviour, is in
[Upgrading to 7.0](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/providers/sqlserver.md#upgrading-to-70).

## Documentation

- [Getting started](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/getting-started.md)
- [SQL Server specifics](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/providers/sqlserver.md)
