# Provider: SQL Server

Package `cl2j.Database.SqlServer`, built on `Microsoft.Data.SqlClient` 6.x. It is the only provider today.
Providers for MySQL and PostgreSQL are planned
([#80](https://github.com/CL2J-Technologies/dotnet-toolkit/issues/80),
[#81](https://github.com/CL2J-Technologies/dotnet-toolkit/issues/81)); this page is where each provider's
specifics live, and the other pages describe the behaviour that is common to them.

## Registration

```cs
services.AddSqlServerDatabase(o => o.ConnectionString = connectionString);                          // default Guid generator
services.AddSqlServerDatabase(o => o.ConnectionString = connectionString, new MyIdentifierGenerator()); // see Keys
services.AddSqlServerDatabase("orders", o => o.ConnectionString = ordersConnectionString);           // a named configuration
```

`AddSqlServerDatabase` registers the command builder, the `DatabaseOptions` and `IDatabase` (a
`SqlServerDatabase`, which opens a new connection per call), and validates the options when the host starts. See
[Getting started](../getting-started.md#3-wire-it-up). The connection you give the library has to be a
`SqlConnection` (`SqlConnection required. 'X' received.` otherwise).

The earlier `SqlServer.Register()` is static and process-wide, still works and is obsolete: it is replaced by the
call above and removed in the next major version.

## What is specific to SQL Server

| Area | Behaviour |
|---|---|
| Identifiers | Wrapped in `[...]`, a `]` in the name doubled. Any column name works: see [how its parameter is named](../schema.md). Names that differ only by case, width or kana count as one parameter name, so the second column is bound under another. The collation takes some other pairs for one, such as `ß` and `ss`: it then refuses them as two columns of a table. |
| Default schema | `dbo`. Other schemas must already exist. |
| Keys | `int`/`long` `Key` is `IDENTITY(1,1)`; `Guid` `Key` is `DEFAULT NEWID()`; the string key constraint is `CONSTRAINT [PK_<Table>] PRIMARY KEY CLUSTERED`. |
| Identity back | `Insert<TIn, TOut>` appends `SELECT CAST(SCOPE_IDENTITY() ...)`. |
| Strings | `varchar`; use `TypeName = "nvarchar(n)"` for Unicode. A `Json` column is `nvarchar(max)`. See [Type mapping](../type-mapping.md). |
| `DateTime` | `datetime2`; parameters are `datetime2` too. |
| Bulk insert | `SqlBulkCopy`: in the caller's transaction, else in one of its own (`UseInternalTransaction`) unless the connection is already in one. See [Bulk insert](../bulk-insert.md). |
| Table existence | `INFORMATION_SCHEMA.TABLES`. |
| Parameter declarations | `nvarchar(4000)`/`varchar(8000)` strings, `decimal(38,18)`, `datetime2`. See [Parameters and the plan cache](../parameters-and-plan-cache.md). |
| Connection strings | `Microsoft.Data.SqlClient` defaults `Encrypt=True`: a server with a self-signed certificate needs `TrustServerCertificate=True` in development. |

## Tested against

SQL Server 2022 in a Testcontainers container (`cl2j.Database.IntegrationTests`). Nothing is claimed for other
versions or for Azure SQL.
