# cl2j.Database.PostgreSql

The PostgreSQL provider for [cl2j.Database](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/README.md),
on Npgsql 11, with binary `COPY` for bulk inserts. Requires PostgreSQL 13 or later.

```powershell
dotnet add package cl2j.Database.PostgreSql
```

<!-- compiled: ReadmePostgreSql1 -->
```csharp
services.AddPostgreSqlDatabase(o => o.ConnectionString = "Host=...;Database=app;Username=...;Password=...");
```

Type mapping, bulk insert and the differences from SQL Server are on the
[PostgreSQL provider page](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/providers/postgresql.md).

## Migrating to 7.0

[Migrating to 7.0](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/migrating-to-7.md)
covers what changes in your code: the registration, the entity calls (`db.Table<T>()`), keys, sessions in place of
`DbConnection` extensions, and bulk insert.

The driver moves to Npgsql 11. Check these:

- A connection string holding `Multiplexing` or `Write Coalescing Buffer Threshold Bytes` is refused, even with
  `Multiplexing=false`.
- The pool metric label is the `Application Name` of the connection string when there is one.
- A reference to `Npgsql.DependencyInjection` kept next to this package makes `AddNpgsqlDataSource` ambiguous.
- The large object API (`NpgsqlLargeObjectManager`) is removed.

The full list is in
[Migrating to 7.0: Npgsql 11](https://github.com/CL2J-Technologies/dotnet-toolkit/blob/main/cl2j.Database/docs/providers/postgresql.md#migrating-to-70-npgsql-11).
