# cl2j.Database documentation

An attribute-driven micro-ORM for .NET, on SQL Server, MySQL and PostgreSQL. Start with [Getting started](getting-started.md).

| Page | What it covers |
|---|---|
| [Migrating to 7.0](migrating-to-7.md) | From 6.x: wiring, entity calls, keys, sessions in place of connection extensions, raw SQL, bulk insert, drivers, providers; with before and after. |
| [Getting started](getting-started.md) | Install, registration, a first CRUD, running without a host. |
| [Entities and attributes](entities-and-attributes.md) | `[Table]`, `[Column]`, `[ForeignKey]`, `[Ignore]` and the rules a class must follow. |
| [Model configuration](model-configuration.md) | `Entity<T>`: describing a class in code, per database; precedence over the attributes; when the model is checked; conventions for every class of a database. |
| [Keys](keys.md) | Who supplies a key (server, key generator, caller), defaults by type, key generators, typed ids, composite keys, `NewKey<TKey>`. |
| [Queries](queries.md) | By example, by key, raw SQL, interpolated SQL (`Sql($"...")`), `AnsiString`, `Exists`, `BuildSelectStatement`, streaming. |
| [Insert, update and delete](insert-update-delete.md) | Writes, `UpdateColumn`, what `Update` sends. |
| [Bulk insert](bulk-insert.md) | The streamed bulk write of each provider, key handling, timeout, numbers. |
| [JSON columns](json-columns.md) | `Json = true` and its pitfalls. |
| [Extending cl2j.Database](extending.md) | What can be replaced or added, with an example that runs and the cost of each. |
| [Type handlers](type-handlers.md) | Properties of your own types (`Email`, `Money`, `OrderId`), or another storage rule for a mapped type. |
| [Transactions](transactions.md) | `BeginTransaction`: a session that carries a transaction. |
| [Sessions](sessions.md) | One connection for several operations: `OpenSession`, `BeginTransaction`, `Use`; ownership, sharing with another library. |
| [Schema](schema.md) | `CreateTable`, `DropTable`, foreign keys, defaults. |
| [Type mapping](type-mapping.md) | The 18 tested types and what each keeps or loses. |
| [Parameters and the plan cache](parameters-and-plan-cache.md) | How parameters are declared and why. |
| [How rows are read](row-reader.md) | The reader generated at build time, the run-time fallback, Native AOT and trimming. |
| [Errors and diagnostics](errors-and-diagnostics.md) | Exceptions, logging, what reaches the logs. |
| [Edge cases](edge-cases.md) | The non-obvious behaviour, with its proof. |
| [SQL Server provider](providers/sqlserver.md) | SQL Server specifics. |
| [SQL Server maintenance](providers/sqlserver-maintenance.md) | Statistics and index maintenance within a time budget: `cl2j.Database.SqlServer.Maintenance`. |
| [MySQL provider](providers/mysql.md) | MySQL 8.0.13 or later: registration, type mapping, bulk insert. |
| [PostgreSQL provider](providers/postgresql.md) | PostgreSQL 13 or later: registration, type mapping, binary COPY. |
| [Implementing a provider](providers/implementing-a-provider.md) | What a provider supplies, to add another database engine. |

Performance numbers are in [`benchmarks/README.md`](../../benchmarks/README.md).
