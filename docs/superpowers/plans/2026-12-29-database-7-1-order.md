# cl2j.Database 7.1.0: order of the work

Branch: `release/7.1.0`. Everything is under #250. One pull request per block, into the release branch.

| Block | Issues | Starts | Plan |
| --- | --- | --- | --- |
| A. SQL Server maintenance | #195 | now | `2026-12-29-sqlserver-maintenance.md` |
| B. Cleanup | #230, #226, #232, #228, #229 | now, beside A | below |
| C. Performance | #252, #251, #253, #254, #255 | after B, which renames the file C edits | below |
| D. Upsert | #238 | after C, which moves the statement cache D uses | `2026-12-29-upsert.md` |
| E. Dependencies | the open Dependabot pull requests | beside C | below |
| F. Documentation samples | #227 | after D, which adds samples | the issue |
| G. Release | version, benchmarks, migration notes | last | below |

A shares only `dotnet-toolkit.slnx`, `floors.json` and the package lists with the others.

## B. Cleanup

One commit per issue, in this order. Each issue holds what is expected.

- **#230** first: the internal `ConnectionExtensions` becomes `TableOperations`; the JSON write options go to a file of their own, `JsonColumnText`. No behaviour changes.
- **#226**: the red test comes first; it is the only bug of the block with #232.
- **#228**: formatters stay matched by reference. It is documented on `IDatabaseFormatter` and pinned by a test. `CacheSizes` holds a reference to its builders until its last assertion.

## C. Performance

Each commit gives the figure of its issue before and after, on the same machine.

- **#252** first. The statements of the default table of a type are kept per command builder, in a `ConditionalWeakTable`, so that a builder that is collected takes them with it. Those of a table named at run time stay with their view.
- **#251**: a minor version may add to the API, so `RelationalCommandBuilder` and `ICommandBuilder` get `GetQuerySingleStatement(TableDescriptor table, Type paramType)`, which returns the text of `GetQueryStatement` by default. SQL Server writes `SELECT TOP (1)`, PostgreSQL ends with `LIMIT 1`, MySQL keeps the default. **A builder that overrides `GetQueryStatement` keeps its text as it is**: the limit is added only when that text is the one the library writes. `Exists` and `QuerySingle(filter)` use it.
- **#253**: SQL Server only, unless the measurement on the two others says otherwise. The steps are chosen from a measurement given in the pull request.
- **#254** and **#255** as their issues say.

## E. Dependencies

Three of the five pull requests pass and two fail (`Microsoft.CodeAnalysis.CSharp` 5.13 across 20 folders, `Microsoft.Data.SqlClient` 8.0 in 2). Find why before anything is merged. The generator must not ask for a newer compiler than the SDK its users have. The SqlClient one concerns the old maintenance tool, which block A removes.

## G. Release

- The Database family goes to 7.1.0. The toolkit line moves only if one of its packages changed.
- Benchmarks against the published 7.0.0, alone on the machine; the tables of `benchmarks/README.md` and `cl2j.Database/README.md` are refreshed.
- A `DryRun` maintenance pass on a real Azure SQL database, run by the owner.
- The state of the release is approved by the owner before the pull request into `main` is opened.
