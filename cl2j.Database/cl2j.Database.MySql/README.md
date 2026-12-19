# cl2j.Database.MySql

The MySQL provider for [cl2j.Database](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/README.md),
on MySqlConnector 3.0. Requires MySQL 8.0.13 or later.

<!-- compiled: ReadmeMySql1 -->
```csharp
services.AddMySqlDatabase(o => o.ConnectionString = "Server=...;Database=app;User ID=...;Password=...");
```

Type mapping, bulk insert, `Guid` storage and the differences from SQL Server are on the
[MySQL provider page](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/providers/mysql.md).

## Upgrading to 7.0

[Migrating to 7.0](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/migrating-to-7.md) covers what changes in your code: the registration, the entity calls (`db.Table<T>()`), keys, sessions in place of `DbConnection` extensions, and bulk insert.

The driver moves to MySqlConnector 3.0. No connection string default changed. Check these:

- Traces use the stable database conventions only; old tag names such as `db.system` and
  `db.statement` are gone.
- A `TransactionScope` with `IsolationLevel.Unspecified` is now `SERIALIZABLE`.

The full list, and how to keep the old behaviour, is in
[Upgrading to 7.0](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/providers/mysql.md#upgrading-to-70-mysqlconnector-30).
