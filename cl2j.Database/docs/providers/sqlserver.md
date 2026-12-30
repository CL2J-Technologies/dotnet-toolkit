# Provider: SQL Server

Package `cl2j.Database.SqlServer`, built on `Microsoft.Data.SqlClient` 8.
The [MySQL](mysql.md) and [PostgreSQL](postgresql.md) providers have pages of their own; the other pages describe
the behaviour that is common to them.

## Registration

<!-- compiled: ProvidersSqlserver1 -->
```cs
services.AddSqlServerDatabase(o => o.ConnectionString = connectionString);
services.AddSqlServerDatabase("orders", o => o.ConnectionString = connectionString);   // a named configuration
```

`AddSqlServerDatabase` registers the command builder, the `DatabaseOptions` and `IDatabase` (a
`SqlServerDatabase`, which opens a new connection per call or session), and validates the options when the host starts. See
[Getting started](../getting-started.md#3-wire-it-up). A connection you give to `database.Use(connection)` has to be a
`SqlConnection` (an `ArgumentException` otherwise).

Options that come from the configuration of the application are set with the `IServiceProvider`: the lambda takes it
first. It runs once, when the options of that database are first needed (at host start, where they are validated, else
when the database is first resolved), so a value bound after the registration is read. A named overload takes it the same way, and so does the one that
registers a derived command builder.

<!-- compiled: ProvidersSqlserver3 -->
```cs
services.AddSqlServerDatabase((provider, o) => o.ConnectionString = provider.GetRequiredService<IConfiguration>().GetConnectionString("Orders"));
```

## What is specific to SQL Server

| Area | Behaviour |
|---|---|
| Identifiers | Wrapped in `[...]`, a `]` in the name doubled. Any column name works: see [how its parameter is named](../schema.md). Names that differ only by case, width or kana count as one parameter name, so the second column is bound under another. The collation takes some other pairs for one, such as `ß` and `ss`: it then refuses them as two columns of a table. |
| Default schema | `dbo`. Other schemas must already exist. |
| Keys | `int`/`long` key the server supplies is `IDENTITY(1,1)`; `Guid` key is `DEFAULT NEWID()`; the string key constraint is `CONSTRAINT [PK_<Table>] PRIMARY KEY CLUSTERED`. |
| Identity back | `Insert<TOut>` appends `SELECT CAST(SCOPE_IDENTITY() ...)`. |
| Strings | `varchar`; use `TypeName = "nvarchar(n)"` for Unicode, on a key or a `match` column whose values come from people above all: see [which values need it](../type-mapping.md#strings-are-varchar-not-nvarchar). A `Json` column is `nvarchar(max)`. |
| `DateTime` | `datetime2`; parameters are `datetime2` too. |
| Bulk insert | `SqlBulkCopy`: in the caller's transaction, else in one of its own (`UseInternalTransaction`) unless the connection is already in one. See [Bulk insert](../bulk-insert.md). |
| Table existence | `INFORMATION_SCHEMA.TABLES`. |
| Parameter declarations | `nvarchar(4000)`/`varchar(8000)` strings, `decimal(38,18)`, `datetime2`. See [Parameters and the plan cache](../parameters-and-plan-cache.md). |
| Connection strings | `Microsoft.Data.SqlClient` defaults `Encrypt=True`: a server with a self-signed certificate needs `TrustServerCertificate=True` in development. |

## Upgrading to 7.0

7.0 moves from `Microsoft.Data.SqlClient` 6 to 8. What changes for an application, and what to do:

| What changes | To keep the old behaviour, or to adapt |
|---|---|
| `MultiSubnetFailover` is on when the connection string does not set it: over TCP, the addresses a server name resolves to are tried in parallel. With the native network interface on Windows, a remote server named without a protocol prefix no longer falls back to Named Pipes. A login attempt is also no longer given the whole `Connect Timeout`: the server is tried again and again, the first time for 8 % of it, then 16 %, and so on, so a server that is always slow to answer, but within the timeout, is never waited for long enough. | `MultiSubnetFailover=False` in the connection string (and the `np:` prefix for Named Pipes). |
| The wait for a pooled connection counts against `Connect Timeout`: under a busy pool, an open can time out sooner. | Raise `Connect Timeout`, or call `AppContext.SetSwitch("Switch.Microsoft.Data.SqlClient.UseOverallConnectTimeoutForPoolWait", false)` before the first use of SqlClient. |
| Microsoft Entra authentication (`Authentication=Active Directory ...`) is no longer in the driver: opening such a connection fails. | Add the package `Microsoft.Data.SqlClient.Extensions.Azure`, in the same version as `Microsoft.Data.SqlClient`. |
| `Azure.Identity` and the `Microsoft.Identity.*` packages no longer come with the provider. | An application that uses them itself references them; with the extension above, `Azure.Identity` 1.21.0 or later. |
| Always Encrypted with `Attestation Protocol=AAS` needs the same Azure extension. | Add `Microsoft.Data.SqlClient.Extensions.Azure`. |
| `Type System Version=SQL Server 2000` and `SQL Server 2005` are refused (`ArgumentException` on open), and SQL Server 2005 is no longer supported. | Remove the setting. |
| `vector(N, float16)` columns are returned as vectors rather than JSON text, when the server negotiates it. | `Vector Type Support=v1` in the connection string. |
| The build warns (`SQLCLIENT001`) when the installed packages of the driver family have different versions. | Use the same version of each. |

`Encrypt`, `TrustServerCertificate` and the authentication method keep their 6.x defaults. Other changes of the
driver that do not reach this library are in its
[release notes](https://github.com/dotnet/SqlClient/tree/main/release-notes).

## Tested against

SQL Server 2022 in a Testcontainers container (`cl2j.Database.IntegrationTests`). Nothing is claimed for other
versions or for Azure SQL.
