# Benchmarks

`cl2j.Database.Benchmarks` compares cl2j.Database with Dapper and EF Core against SQL Server,
using [BenchmarkDotNet](https://benchmarkdotnet.org). It is not a test project and CI does not run
it; CI only builds it.

## What is measured

Every suite has a hand-written ADO.NET baseline (typed `GetInt32`/`GetString`/... calls, no
reflection). The `Ratio` column is relative to it, so 1.00 means "as fast as hand-written code".
All benchmarks are async, return what they read (so nothing is optimised away), and run with
`[MemoryDiagnoser]`: allocations matter as much as time for a mapper.

| Suite | Shape | Contenders |
| --- | --- | --- |
| `ListBenchmarks` | `SELECT` every row, 1 / 100 / 10,000 rows | cl2j `Query`, Dapper `QueryAsync`, EF Core LINQ and raw SQL (both `AsNoTracking`) |
| `ByKeyBenchmarks` | one row by key, parameterized (1,000-row table) | cl2j `QuerySingle` (SQL) and `QueryKey`, Dapper `QuerySingleOrDefaultAsync`, EF Core LINQ and raw SQL |
| `InsertBenchmarks` | one insert, identity returned | cl2j `Insert<T, int>`, Dapper `ExecuteScalarAsync`, EF Core `Add` + `SaveChangesAsync` |
| `MappingBenchmarks` | map 1 / 100 / 10,000 rows from an in-memory `DataTableReader`, **no database** | cl2j `Read<T>`, Dapper `Parse<T>` |
| `BulkInsertBenchmarks` | insert 10,000 / 100,000 / 1,000,000 rows into an empty table | cl2j `BulkInsert`, hand-written `SqlBulkCopy` (baseline), the same hand-written copy in a transaction (`UseInternalTransaction`), EF Core `AddRange` + `SaveChangesAsync` |
| `DapperBulkInsertBenchmarks` | insert 10,000 rows | Dapper `ExecuteAsync` over the list in one transaction, hand-written `SqlBulkCopy` |
| `FilterBenchmarks` | does a row match a filter, and the first one that does; 1 / 1,000 / 100,000 matching rows of 200,000, on a column **with no index** | cl2j `Exists` and `QuerySingle` by filter, Dapper `ExecuteScalarAsync` and `QueryFirstOrDefaultAsync`, EF Core LINQ `AnyAsync` and `FirstOrDefaultAsync` (`AsNoTracking`) |

The filter suite keeps the table at 200,000 rows and marks, evenly spread, the rows that match. The
column it filters on is neither a key nor indexed, so the server scans the table until it has its row:
with a single match, which is the last row, every contender makes it read the whole table, and the
time is that scan. With 1,000 matches the first one is at row 200, with 100,000 at row 2. Every
contender asks for one row. What the server received, read from its plan cache:

| Contender | `Exists` | `QuerySingle` by filter |
| --- | --- | --- |
| ADO.NET and Dapper | `SELECT TOP (1) 1 FROM [Client] WHERE [Balance]=@Balance` | `SELECT TOP (1) [Id], [Name], [Balance], [Active], [CreatedOn] FROM [Client] WHERE [Balance]=@Balance` |
| cl2j.Database 7.1.0 | `SELECT TOP (1) [Id],[Name],[Balance],[Active],[CreatedOn] FROM [Client] WHERE [Balance]=@Balance` | the same statement |
| cl2j.Database 7.0.0 | the same without `TOP (1)` | the same without `TOP (1)` |
| EF Core | `SELECT CASE WHEN EXISTS (SELECT 1 FROM [Client] AS [c] WHERE [c].[Balance] = @marker) THEN CAST(1 AS bit) ELSE CAST(0 AS bit) END` | `SELECT TOP(1) [c].[Id], ... FROM [Client] AS [c] WHERE [c].[Balance] = @marker` |

cl2j's `Exists` asks for the columns of the row, where the others ask for a constant. The parameter of
the `decimal(12,2)` column is declared `decimal(12,2)` by the hand-written code and EF Core,
`decimal(38,18)` by cl2j.Database and `decimal(1,0)` by Dapper; none of them makes the server convert
the column, and in 7.1.0 every contender reads the same pages: 1,557, 9 and 3 at 1, 1,000 and 100,000
matches.

The mapping suite isolates the library's own overhead, which the network round trip hides in the
four end-to-end suites. EF Core cannot take part in it: it builds its own readers and has no
"map this reader" entry point.

Each end-to-end suite drops and recreates its `Client` table in `[GlobalSetup]` (using
cl2j.Database DDL and `BulkInsert`) and seeds deterministic rows, so all it needs is an empty
server. The table is dropped again in `[GlobalCleanup]`.

### Connection policy

Every contender in the end-to-end suites opens a pooled `SqlConnection` per operation and disposes
it, which is how application code normally behaves. EF Core builds a `DbContext` per operation too,
from options (and so a compiled model) created once. Nobody reuses a connection another contender
could not.

### What this does not measure

- **Large result sets, wide rows, joins, JSON columns, transactions, concurrency.**
- **EF Core features** such as change tracking, relationships and migrations. The EF numbers are
  its read-only, no-tracking path, which is the fair comparison with a mapper.
- **Anything about a production server.** See the caveat below.

## Run it

You need the .NET 10 SDK and a SQL Server. Any empty one will do; a container is the easiest:

```bash
docker run -d --name cl2j-bench -e ACCEPT_EULA=Y -e "MSSQL_SA_PASSWORD=<a strong password>" \
  -p 14330:1433 mcr.microsoft.com/mssql/server:2022-latest

export CL2J_BENCH_SQL="Server=localhost,14330;User Id=sa;Password=<the same password>;TrustServerCertificate=True"
dotnet run -c Release --project benchmarks/cl2j.Database.Benchmarks

docker rm -f cl2j-bench
```

`CL2J_BENCH_SQL` is required; the program stops with a message if it is missing (except when only
the mapping suite is selected, which needs no server). Pass BenchmarkDotNet arguments after `--`
to select suites, for example `-- --filter "*Mapping*"` or `-- --filter "*ByKey*"`.

The whole run takes about 6 minutes without `FilterBenchmarks`, whose time with this job was not
measured. The end-to-end suites use BenchmarkDotNet's
`ShortRun` job (1 launch, 3 warm-ups, 3 iterations) to stay in that budget; the mapping suite,
which is quiet, uses 3 warm-ups and 15 iterations. Treat the `Error` column of the end-to-end
results as real: with three iterations, differences of a few percent are noise. Set
`CL2J_BENCH_JOB=default` to run the end-to-end suites with BenchmarkDotNet's default job instead:
it takes longer (about 30 minutes for everything, bulk insert and the filter suite, about 9 minutes, included) and gives much tighter
error bars, which is what the results below use.

### Cold start

`cl2j.Database.ColdStart` measures what BenchmarkDotNet cannot, the first `Query<T>` of a process.
It is a small console program that starts itself: one discarded process (to warm the operating
system's file cache), then `--runs` measured ones (7 by default), each timing the first and the
second `Query<T>` of a six-column, 100-row result on a connection that is already open. It
prints one table row: the median and the range of the first call, and the median of the second. It
references cl2j.Database only.

```bash
dotnet run -c Release --project benchmarks/cl2j.Database.ColdStart -- --runs 11
dotnet run -c Release --project benchmarks/cl2j.Database.ColdStart -- --runs 11 --fallback
CL2J_DB_VERSION=6.6.2 dotnet run -c Release --project benchmarks/cl2j.Database.ColdStart -- --runs 11
```

It needs `CL2J_BENCH_SQL` like the benchmarks. `--fallback` sets
`DbReaderExtensions.DisableGeneratedReadersSwitch`, so the run-time reader is used instead of the
generated one (the switch means nothing to a version before 6.7.0). `CL2J_DB_VERSION` measures a
published package, as for the benchmarks.

## Results

cl2j.Database 7.0 (`release/7.0.0` at d2fdc91), BenchmarkDotNet 0.15.8 (default job for the end-to-end suites),
.NET 10.0.16 (SDK 10.0.116), Microsoft.Data.SqlClient 8.0.0, EF Core 10.0.15, Dapper 2.1.100, SQL Server 2022
(CU28, 16.0.4325.4; `mcr.microsoft.com/mssql/server:2022-latest`) in Docker, on Ubuntu 26.04.1 in WSL 2, Release
build. Measured on 2026-12-26. The tables below are the first of two passes; the second pass, and the same two
passes of 6.7.0, are in [7.0 against 6.7.0](#70-against-670-default-job-two-passes-of-each).

The version comparisons below, up to the 7.0 one, keep the figures they were measured with, on earlier days and on
earlier .NET and driver builds (for 6.7.0: .NET 10.0.15, Microsoft.Data.SqlClient 6.1.8).

**Caveat.** One run per table, on a single AMD Ryzen 9 9950X workstation (32 logical cores), inside
WSL 2, with SQL Server in a Docker container on the same machine. The machine was otherwise idle: Windows CPU 1 to
2 percent before each pass, and a WSL load average of 0.23 or less before the three passes that started on a quiet
machine (the fourth started right after the third). The only other process of note was an idle development web
server of another project in WSL, under 1 percent of a core. Loopback
networking is far faster than a real network, so the database round trip is smaller here than in
any deployment. Read the numbers as relative (ratio and allocations), not absolute, and re-run on
your own setup before drawing a conclusion.

### List: select all rows

**1 row**

| Method | Mean | Ratio | Allocated | Alloc ratio |
| --- | ---: | ---: | ---: | ---: |
| ADO.NET (hand-written) | 662 us | 1.00 | 5.88 KB | 1.00 |
| cl2j.Database (`Query`) | 689 us | 1.04 | 7.00 KB | 1.19 |
| cl2j.Database (`QueryStream`) | 650 us | 0.98 | 7.50 KB | 1.27 |
| Dapper | 679 us | 1.03 | 6.91 KB | 1.17 |
| EF Core 10 (LINQ) | 798 us | 1.20 | 73.93 KB | 12.57 |
| EF Core 10 (raw SQL) | 801 us | 1.21 | 80.56 KB | 13.69 |

**100 rows**

| Method | Mean | Ratio | Allocated | Alloc ratio |
| --- | ---: | ---: | ---: | ---: |
| ADO.NET (hand-written) | 683 us | 1.00 | 18.09 KB | 1.00 |
| cl2j.Database (`Query`) | 702 us | 1.03 | 22.20 KB | 1.23 |
| cl2j.Database (`QueryStream`) | 687 us | 1.01 | 20.74 KB | 1.15 |
| Dapper | 739 us | 1.08 | 27.52 KB | 1.52 |
| EF Core 10 (LINQ) | 848 us | 1.24 | 104.76 KB | 5.79 |
| EF Core 10 (raw SQL) | 823 us | 1.21 | 111.33 KB | 6.16 |

**10,000 rows**

| Method | Mean | Ratio | Allocated | Alloc ratio |
| --- | ---: | ---: | ---: | ---: |
| ADO.NET (hand-written) | 4.57 ms | 1.00 | 1,732 KB | 1.00 |
| cl2j.Database (`Query`) | 4.61 ms | 1.01 | 1,665 KB | 0.96 |
| cl2j.Database (`QueryStream`) | 4.43 ms | 0.97 | 1,791 KB | 1.03 |
| Dapper | 5.35 ms | 1.17 | 2,229 KB | 1.29 |
| EF Core 10 (LINQ) | 5.65 ms | 1.24 | 3,692 KB | 2.13 |
| EF Core 10 (raw SQL) | 5.83 ms | 1.28 | 3,698 KB | 2.14 |

`QueryStream` reads the same rows and hands them over one at a time instead of building a list. Its
total allocation is close to `Query`'s, higher in two cases and lower in one: 7.50 against 7.00 KB at
1 row, 20.74 against 22.20 KB at 100 rows, and 1,791 against 1,665 KB at 10,000 rows (about 8 percent
more). The cause of the
differences was not profiled. What the code does differently is that no list of 10,000 rows is ever
held, and this run's counters agree: at 10,000 rows `QueryStream` shows no generation 1 or
generation 2 collection, where `Query` shows 125 and 39 per 1,000 operations. Peak memory was not
measured.

### By key: one row, parameterized

The hand-written baseline of this pass was quiet (654 us, StdDev 14 us). Between the two passes of 7.0, though,
`QuerySingle` went from 0.95 to 1.07 of its baseline (624 and 688 us against 654 and 641 us): a swing of 12
percent for the same code, so read the by-key ratios as "within about 10 percent of hand-written code", not as a
ranking.

| Method | Mean | Ratio | Allocated | Alloc ratio |
| --- | ---: | ---: | ---: | ---: |
| ADO.NET (hand-written) | 654 us | 1.00 | 6.70 KB | 1.00 |
| cl2j.Database (QuerySingle, SQL) | 624 us | 0.95 | 7.88 KB | 1.17 |
| cl2j.Database (QueryKey) | 670 us | 1.02 | 9.13 KB | 1.36 |
| Dapper | 669 us | 1.02 | 7.95 KB | 1.19 |
| EF Core 10 (LINQ) | 772 us | 1.18 | 76.46 KB | 11.41 |
| EF Core 10 (raw SQL) | 823 us | 1.26 | 82.21 KB | 12.26 |

### Insert: one row

| Method | Mean | Ratio | Allocated | Alloc ratio |
| --- | ---: | ---: | ---: | ---: |
| ADO.NET (hand-written) | 1.73 ms | 1.00 | 7.58 KB | 1.00 |
| cl2j.Database | 1.74 ms | 1.01 | 10.85 KB | 1.43 |
| Dapper | 1.69 ms | 0.98 | 8.33 KB | 1.10 |
| EF Core 10 (Add + SaveChanges) | 1.93 ms | 1.12 | 83.79 KB | 11.06 |

### Mapping only (no database)

The mapping suite needs no server and ran inside the full run; its errors are small (1.4 and 18 ns on the cl2j
cases at 1 and 100 rows), so this table comes from the full run.

| Method | Rows | Mean | Ratio | Allocated | Alloc ratio |
| --- | ---: | ---: | ---: | ---: | ---: |
| Hand-written mapping | 1 | 208 ns | 1.00 | 1.05 KB | 1.00 |
| cl2j.Database `Read<T>` | 1 | 284 ns | 1.36 | 1.26 KB | 1.20 |
| Dapper `Parse<T>` | 1 | 333 ns | 1.60 | 1.12 KB | 1.07 |
| Hand-written mapping | 100 | 6.73 us | 1.00 | 19.34 KB | 1.00 |
| cl2j.Database `Read<T>` | 100 | 6.96 us | 1.03 | 19.55 KB | 1.01 |
| Dapper `Parse<T>` | 100 | 6.49 us | 0.96 | 19.41 KB | 1.00 |
| Hand-written mapping | 10,000 | 1.77 ms | 1.00 | 1,898 KB | 1.00 |
| cl2j.Database `Read<T>` | 10,000 | 1.74 ms | 0.98 | 1,898 KB | 1.00 |
| Dapper `Parse<T>` | 10,000 | 1.69 ms | 0.95 | 1,898 KB | 1.00 |

### Reading the results

- Against a real server, cl2j.Database is within 4 percent of the hand-written loop for lists from 1 to
  10,000 rows (`Query` ratios 1.04, 1.03 and 1.01, with error bars of a few percent; 1.01, 0.92 and 0.98 in the
  second pass); the round trip dominates. The by-key and insert rows show a fixed allocation cost of 1.17 to 1.43
  times the hand-written allocations for cl2j.Database. That cost is higher
  than it was in 6.7.0 (1.14 to 1.31): see [7.0 against 6.7.0](#70-against-670-default-job-two-passes-of-each).
- EF Core allocates 5.8 to 13.7 times as much on small reads (list at 1 and 100 rows, by key and insert),
  because a context, a query pipeline and result materialisation are built per call; at 10,000 rows it is 2.1
  times. Its time overhead is 20 to 28 percent on the list reads (1.20 to 1.28), 18 and 26 percent by key and 12
  percent on the insert (1.12).
- Without the network, the mapper itself is at parity with Dapper and hand-written code from about
  100 rows (cl2j.Database and Dapper: 1.03 and 0.96 at 100 rows, 0.98 and 0.95 at 10,000). Only at a single row does
  cl2j.Database's fixed per-call cost show: 75 ns more than hand-written code (74 ns in the second pass). A real round trip of hundreds of microseconds makes it invisible.
- The default job's `Error` values are a few percent, but the suites are measured one after the
  other and the hand-written baseline itself moves between passes (one-row list read 652 to 686 us, 100 rows 683
  to 746 us, 10,000 rows 4.55 to 4.67 ms, by key 641 to 685 us, over four passes, two of each version), and the same
  cl2j.Database code moves by as much (by key, 624 and 688 us). Differences under about 10 percent in time between
  cl2j.Database, Dapper and ADO.NET in the end-to-end tables are not significant.

## Comparing cl2j.Database versions

The same benchmark code can run against a published package instead of this repository's source:

```bash
CL2J_DB_VERSION=4.1.1 CL2J_BENCH_JOB=default dotnet run -c Release --project benchmarks/cl2j.Database.Benchmarks -- --filter "*Mapping*"
```

`CL2J_DB_VERSION` swaps the project references for `cl2j.Database` and `cl2j.Database.SqlServer` at that
version, and defines `CL2J_PACKAGE`, which selects the 6.x API in the benchmark code (connection extensions,
`SqlServer.Register()`) and leaves out `QueryStream`. `CL2J_BENCH_JOB=default` switches the end-to-end suites from
`ShortRun` to BenchmarkDotNet's default job, which gives tight error bars.

The switch works for the versions before 7.0, whose API the `CL2J_PACKAGE` branches call. 4.1.1 and 5.0.0
compiled against the benchmarks when they were measured and were not rebuilt for this page; 6.7.0 was rebuilt
for the 7.0 comparison (both programs build, with `QueryStream` omitted). 7.0 and later are measured from source: the
connection extensions the `CL2J_PACKAGE` branches call do not exist in 7.0, so a 7.0 package does not build with
the switch. The 6.7.0 numbers of the 7.0 comparison come from the 6.7.0 release commit instead, which keeps
`QueryStream` (see that section).

### Was there a read regression? (one run, same machine, before 7.0)

No. cl2j.Database 4.1.1 (before the `SequentialAccess` removal and the `GetOrdinal` change), 5.0.0 and
6.5.2 are within noise of each other on time; the end-to-end calls sit at hand-written ADO.NET speed
in all three. The only visible change is allocations: 4.1.1 allocated more per call
(List 1 row 10.05 KB vs 6.83 KB, ByKey 11.7 KB vs 7.8 KB), because `SequentialAccess` was costing
memory, not saving it.

| Mean (default job) | 4.1.1 | 5.0.0 | 6.5.2 |
| --- | ---: | ---: | ---: |
| Mapping 1 row | 472 ns | 483 ns | 493 ns |
| Mapping 100 rows | 6.97 us | 6.98 us | 7.09 us |
| Mapping 10,000 rows | 1.85 ms | 1.85 ms | 1.88 ms |
| List 100 rows | 757 us | 723 us | 699 us |
| List 10,000 rows | 5.00 ms | 4.80 ms | 4.97 ms |
| ByKey (QuerySingle) | 735 us | 709 us | 680 us |

The 1-row mapping case is about 2.3 times hand-written code (Dapper: 1.5 times) in every version: a
fixed per-call cost, not a regression.

### Where the fixed per-call cost goes (throwaway experiments on 6.5.2)

| Experiment | Mapping 1 row | Mapping 100 / 10k | End-to-end |
| --- | ---: | ---: | ---: |
| baseline 6.5.2 | 493 ns, 1.58 KB | 7.09 us / 1.88 ms | |
| `Script.Execute` through a cached delegate instead of `InvokeMember` | 284 ns (-42%), 1.21 KB (-0.37 KB) | no change | ByKey -0.37 KB |
| fixed ordinals instead of `GetOrdinal` | 461 ns (-6%, within noise), same bytes | no change | ByKey -0.4 KB |
| `SequentialAccess` back in `ReadBehavior` | not applicable | | List/ByKey: no time or allocation change |

Only the delegate was kept. Going back on the ordinals would bring back #25 for a gain within noise,
and `SequentialAccess` changed nothing measurable while making the reader depend on column order.

### 6.5.3: the bound delegate (default job, same machine)

`Script.Execute<TIn, TOut>` now binds the generated method to a `Func<TIn, TOut>` once and calls that,
instead of going through `Type.InvokeMember` on every call.

| Method | Rows | Mean | Ratio | Allocated | Alloc ratio |
| --- | ---: | ---: | ---: | ---: | ---: |
| Hand-written mapping | 1 | 218 ns | 1.00 | 1.05 KB | 1.00 |
| cl2j.Database `Read<T>` | 1 | 284 ns | 1.30 | 1.21 KB | 1.16 |
| Dapper `Parse<T>` | 1 | 338 ns | 1.55 | 1.12 KB | 1.07 |
| Hand-written mapping | 100 | 6.74 us | 1.00 | 19.34 KB | 1.00 |
| cl2j.Database `Read<T>` | 100 | 6.68 us | 0.99 | 19.51 KB | 1.01 |
| Dapper `Parse<T>` | 100 | 6.63 us | 0.98 | 19.41 KB | 1.00 |
| Hand-written mapping | 10,000 | 1.88 ms | 1.00 | 1,898 KB | 1.00 |
| cl2j.Database `Read<T>` | 10,000 | 2.07 ms | 1.11 | 1,898 KB | 1.00 |
| Dapper `Parse<T>` | 10,000 | 2.01 ms | 1.07 | 1,898 KB | 1.00 |

The fixed per-call cost drops from about 2.3 times hand-written code to 1.3 times, below Dapper's.
The 10,000-row rows are noisy in this run (Dapper's error is ±160 us); the earlier runs had all three
at 1.85 to 1.93 ms, and the delegate does not touch the per-row loop. End to end, the gain is
invisible behind the round trip.

### 6.5.2 against 6.5.3, end to end (default job, one session)

Both versions were measured in the same session, against the same SQL Server container: 6.5.3 is
this repository's source, and 6.5.2 is the published package (`CL2J_DB_VERSION=6.5.2`, cl2j cases only).
Each cell gives the mean time, then the allocations.

| Case | ADO.NET | cl2j 6.5.2 | cl2j 6.5.3 | Dapper | EF Core (LINQ) | EF Core (raw SQL) |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| List, 1 row | 682 us, 5.70 KB | 696 us, 6.83 KB | 665 us, 6.46 KB | 673 us, 6.66 KB | 801 us, 73.8 KB | 776 us, 80.3 KB |
| List, 100 rows | 712 us, 17.9 KB | 731 us, 22.0 KB | 710 us, 21.7 KB | 666 us, 27.3 KB | 813 us, 104.6 KB | 828 us, 111.1 KB |
| List, 10,000 rows | 4.79 ms, 1,731 KB | 4.91 ms, 1,664 KB | 4.85 ms, 1,664 KB | 5.45 ms, 2,228 KB | 6.09 ms, 3,693 KB | 6.36 ms, 3,700 KB |
| By key (`QuerySingle`) | 655 us, 6.52 KB | 696 us, 7.82 KB | 671 us, 7.45 KB | 716 us, 7.70 KB | 809 us, 76.2 KB | 773 us, 82.0 KB |
| By key (`QueryKey`) | | 708 us, 8.63 KB | 651 us, 8.26 KB | | | |
| Insert, one row | 1.69 ms, 7.38 KB | 1.81 ms, 9.5 KB | 1.70 ms, 9.5 KB | 1.71 ms, 8.05 KB | 1.85 ms, 83.6 KB | |

- The measurable difference between the two versions is in allocations: 0.37 KB less per read in
  6.5.3. Allocations are deterministic, so this holds from run to run.
- The time differences between 6.5.2 and 6.5.3 (3 to 7 percent) are drift between the two passes,
  not the change: the delegate saves about 0.2 us per call. Insert proves it. It does not go through
  the changed code (9.5 KB in both versions), yet it shows the same 6 percent gap.
- The overall picture is unchanged. cl2j.Database is at parity with hand-written ADO.NET and Dapper,
  and at 10,000 rows it is faster and allocates less than Dapper. EF Core is 15 to 30 percent slower
  and allocates 6 to 14 times as much on small reads.

### 6.7.0 steady state against 6.6.2 and the code before the extensibility work

Question: did the 6.7.0 extensibility work (custom type handlers, #86, the type mapper, #151, and table
views, #152) slow down an entity that uses none of it?

Three builds were measured, in one SQL Server container, with the default job and with each case
paired with its own hand-written ADO.NET baseline (the same code in every pass):

- **6.6.2**, the published package (`CL2J_DB_VERSION=6.6.2`), two passes;
- **pre-#86**, the release branch at c13bd49, just before custom type handlers, two passes;
- **6.7.0**, this repository's source at 518397d: the full run of 2026-12-03 (the Results tables of that date), and a second,
  cl2j-only pass.

Run order: 6.7.0 (full run), 6.6.2, pre-#86, pre-#86, 6.6.2, 6.7.0 (second pass). Each cell gives the mean,
then the ratio to the hand-written baseline of the same pass. The mapping cases need no server; for
6.7.0 they come from the mapping-only run behind the Mapping table of that date and from the second pass,
not from the full run, whose 100-row cl2j case was noisy (error of 2.2 us on 10.2 us).

| Case | 6.6.2, pass 1 | 6.6.2, pass 2 | pre-#86, pass 1 | pre-#86, pass 2 | 6.7.0, full run | 6.7.0, second pass |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| List, 1 row | 747 us, 1.00 | 702 us, 0.92 | 734 us, 1.05 | 722 us, 1.03 | 736 us, 1.08 | 738 us, 1.02 |
| List, 100 rows | 807 us, 1.04 | 734 us, 0.90 | 752 us, 0.96 | 792 us, 0.99 | 752 us, 0.98 | 767 us, 1.05 |
| List, 10,000 rows | 5.03 ms, 0.93 | 5.05 ms, 0.95 | 5.00 ms, 0.94 | 5.12 ms, 1.03 | 4.94 ms, 1.04 | 5.03 ms, 1.00 |
| By key (`QuerySingle`) | 730 us, 1.00 | 701 us, 0.95 | 716 us, 0.98 | 738 us, 1.02 | 744 us, 0.92 (noisy baseline) | 771 us, 1.05 |
| By key (`QueryKey`) | 777 us, 1.06 | 749 us, 1.02 | 745 us, 1.01 | 709 us, 0.98 | 745 us, 0.92 (noisy baseline) | 726 us, 0.99 |
| Insert, one row | 1.90 ms, 0.98 | 1.95 ms, 0.98 | 1.95 ms, 1.02 | 1.91 ms, 1.01 | 2.08 ms, 1.01 | 1.95 ms, 1.02 |
| Mapping, 1 row | 316 ns, 1.34 | 339 ns, 1.38 | 321 ns, 1.30 | 327 ns, 1.42 | 295 ns, 1.30 (mapping-only run) | 308 ns, 1.31 |
| Mapping, 100 rows | 8.75 us, 1.13 (error 1.5 us) | 7.77 us, 1.02 | 7.82 us, 0.99 | 8.04 us, 1.03 | 7.36 us, 1.02 (mapping-only run) | 7.88 us, 1.00 |
| Mapping, 10,000 rows | 2.36 ms, 1.06 (error 243 us) | 2.08 ms, 0.98 | 2.00 ms, 1.02 | 1.98 ms, 0.99 | 1.86 ms, 0.98 (mapping-only run) | 1.96 ms, 0.98 |

Allocations are deterministic, so one value per build is enough. Passes of one build agree to within
0.02 KB on the small cases and 0.6 KB at 10,000 rows; where they differ at all, the second pass is shown
for 6.6.2.

| Case | 6.6.2 | pre-#86 | 6.7.0 |
| --- | ---: | ---: | ---: |
| List, 1 row | 6.49 KB | 6.54 KB | 6.54 KB |
| List, 100 rows | 21.70 KB | 21.74 KB | 21.74 KB |
| List, 10,000 rows | 1,664 KB | 1,664 KB | 1,664 KB |
| By key (`QuerySingle`) | 7.48 KB | 7.52 KB | 7.48 KB (7.49 in the second pass) |
| By key (`QueryKey`) | 8.29 KB | 8.34 KB | 8.34 KB |
| Insert, one row | 9.63 KB | 9.63 KB | 9.64 KB |
| Mapping, 1 row | 1.21 KB | 1.26 KB | 1.26 KB |
| Mapping, 100 rows | 19.51 KB | 19.55 KB | 19.55 KB |
| Mapping, 10,000 rows | 1,898 KB | 1,898 KB | 1,898 KB |

- **No steady-state time difference is established between the three builds.** The ratios to the
  baseline of the end-to-end cases span 0.90 to 1.06 for 6.6.2, 0.94 to 1.05 for pre-#86 and 0.92 to 1.08
  for 6.7.0: the ranges overlap, and no build is above the others in every case. The hand-written
  baseline, the same code in every pass, moves between passes by 12 percent (List 1 row, 681 to
  764 us), 11 percent (List 100 rows, 734 to 816 us), 15 percent (List 10,000 rows, 4.74 to 5.44 ms)
  and 10 percent (Insert, 1.89 to 2.07 ms). Two passes of the same build differ by as much: 6.6.2,
  List 100 rows, 807 against 734 us. These runs cannot resolve a difference under about 10 percent. In
  the 6.7.0 full run the by-key baseline was noisy (830 us, StdDev 145 us), which is why both by-key
  ratios read 0.92 there; without that pass the by-key baseline stays within 727 to 737 us.
- **The one-row mapping case is not faster or slower in a way these runs show.** 6.7.0 reads 295 and
  308 ns, against 316 and 339 ns for 6.6.2 and 321 and 327 ns for pre-#86, but the hand-written baseline
  of the same passes ranges from 225 to 249 ns, and the ratios (1.30 and 1.31, 1.34 and 1.38, 1.30 and
  1.42) overlap.
- **Allocations are the same between pre-#86 and 6.7.0, with two tiny exceptions:** `QuerySingle`
  7.52 KB, then 7.48 and 7.49 KB, and Insert 9.63, then 9.64 KB. The other cases are identical.
- **6.7.0 allocates 0.04 to 0.06 KB more than 6.6.2 on some calls, and nothing per row.** The
  differences are +0.05 KB at List 1 row, +0.04 to +0.06 KB at List 100 rows, +0.05 KB for `QueryKey`
  and +0.05 and +0.04 KB for mapping 1 and 100 rows; `QuerySingle` (7.48 KB, 7.48 and 7.49 KB) and
  Insert (9.63 and 9.64 KB) differ by 0.01 KB at most. The 10,000-row figures differ by less than the
  0.6 KB spread between passes of one build, under 0.1 byte per row.

So, for an entity that uses none of the extensibility, the measurements show no slowdown in time and
no more allocation than a few hundredths of a kilobyte per call. What they cannot show is a
difference below about 10 percent in time. Cases that use a handler, a mapper or a table view were not
measured.

### Cold start, 6.6.2 against 6.7.0

6.7.0 generates the row reader at build time instead of compiling it with Roslyn on the first read. The
first read of a type in a process no longer compiles anything:

| Cold start (first `Query<T>`, 11 processes) | Median | Range | Second call, median |
| --- | ---: | ---: | ---: |
| 6.6.2, reader compiled with Roslyn | 818 ms | 808 to 848 ms | 2.3 ms |
| 6.7.0, generated reader | 16.8 ms | 15.9 to 17.3 ms | 1.6 ms |
| 6.7.0, run-time reader (`DisableGeneratedReadersSwitch`) | 23.3 ms | 22.8 to 24.4 ms | 2.0 ms |

The first call is timed on an open connection, after a `SELECT 1`. It includes running the query (a
computed 100-row, six-column result) and everything else the process does for the first time on that
path; how the 16.8 ms splits between those and cl2j.Database was not measured. The run-time reader,
which is the fallback for a type the generator cannot handle, builds an expression tree on the first
read and costs about 6.5 ms more than the generated one. The first call of 6.7.0 is about 49 times
shorter than 6.6.2's.

### Generated reader against run-time reader (steady state)

The run-time reader (expression tree, built on the first read) and the generated reader were compared
on the mapping suite, 6.7.0, in two mapping-only runs one after the other (generated, then
run-time). Each benchmark process reported which reader it used: the run-time reader in all 6 processes
of the second run, the generated one in all 9 of the first. The run-time reader was switched on by a
throwaway module initializer that set the `cl2j.Database.DisableGeneratedReaders` switch; that
initializer is not part of the repository. An application turns the switch on as described in
[Turning the generated readers off](../cl2j.Database/docs/row-reader.md#turning-the-generated-readers-off).

| Rows | Generated reader | Run-time reader | Allocated (both) |
| ---: | ---: | ---: | ---: |
| 1 | 295 ns, 1.30 | 318 ns, 1.41 | 1.26 KB |
| 100 | 7.36 us, 1.02 | 7.63 us, 0.99 | 19.55 KB |
| 10,000 | 1.86 ms, 0.98 | 1.88 ms, 1.01 | 1,898 KB |

Each cell gives the mean and the ratio to the hand-written baseline of the same run (baselines: 228 and
226 ns, 7.24 and 7.71 us, 1.89 and 1.86 ms). At 100 and 10,000 rows the ratios are at parity and the
allocations are identical. At one row the run-time reader reads 24 ns slower, which is the largest
difference seen; the run-time reader's ratio of 1.41 and the generated reader's 1.30 come from different
passes, and a third pass of the generated reader (the 6.7.0 second pass) gave 308 ns, 1.31, while an
earlier run-time pass, not verified the way the second one was, gave 309.5 ns, 1.37. So the difference at
one row is at most about 25 ns per call, and not established beyond one pair of passes; it is invisible
behind a database round trip of hundreds of microseconds. The speed of the conversion of a type handler
on the run-time reader was not measured.

### 7.0 against 6.7.0 (default job, two passes of each)

Question: what did 7.0 change on the hot paths (sessions and `db.Table<T>()` in place of the connection
extensions, streamed `BulkInsert`, filter values bound from their column, frozen descriptors) and on the driver
(Microsoft.Data.SqlClient 8.0.0 in 7.0, 6.1.8 in 6.7.0)?

Both versions were measured on 2026-12-26, in one SQL Server container, with the default job, each case paired
with the hand-written ADO.NET baseline of its own pass, so that a driver difference is not credited to or blamed
on the library. Run order: 7.0, 6.7.0, the cold start (four repeats), 6.7.0, 7.0.

- **7.0** is this repository's source at d2fdc91 (`release/7.0.0`), with the benchmark code of that commit.
- **6.7.0** is the source and the benchmark code of commit 17ff532, the 6.7.0 release on `main`, built from there
  (Microsoft.Data.SqlClient 6.1.8, resolved by the project). Its benchmark code calls the connection extensions
  (`connection.Query<Client>(...)`); 7.0's goes through `Sessions.Use(connection)` and, for `QueryKey`, `Insert` and
  `BulkInsert`, `Table<Client>()`. The session and the view are part of what a 7.0 call costs, so they are in the
  numbers. This keeps `QueryStream` in the comparison, which the package build leaves out (see above).
- The benchmark code of d2fdc91 also builds against the published 6.7.0 package (`CL2J_DB_VERSION=6.7.0`, both
  programs, `QueryStream` omitted); the numbers below do not come from that build.
- EF Core (10.0.15) and Dapper (2.1.100) ran on the driver of their own build, like the hand-written baseline.

Each cell gives the mean, then the ratio to the hand-written baseline of the same pass. The mapping cases need no
server.

| Case | 6.7.0, pass 1 | 6.7.0, pass 2 | 7.0, pass 1 | 7.0, pass 2 |
| --- | ---: | ---: | ---: | ---: |
| List, 1 row | 666 us, 1.01 | 651 us, 0.95 | 689 us, 1.04 | 658 us, 1.01 |
| List, 100 rows | 710 us, 0.95 | 701 us, 0.97 | 702 us, 1.03 | 677 us, 0.92 |
| List, 10,000 rows | 4.52 ms, 0.97 | 4.77 ms, 1.05 | 4.61 ms, 1.01 | 4.54 ms, 0.98 |
| `QueryStream`, 1 row | 717 us, 1.09 | 700 us, 1.02 | 650 us, 0.98 | 644 us, 0.99 |
| `QueryStream`, 100 rows | 692 us, 0.93 | 699 us, 0.96 | 687 us, 1.01 | 701 us, 0.95 |
| `QueryStream`, 10,000 rows | 4.09 ms, 0.88 | 4.13 ms, 0.91 | 4.43 ms, 0.97 | 4.21 ms, 0.91 |
| By key (`QuerySingle`) | 662 us, 1.02 | 681 us, 0.99 | 624 us, 0.95 | 688 us, 1.07 |
| By key (`QueryKey`) | 685 us, 1.06 | 680 us, 0.99 | 670 us, 1.02 | 681 us, 1.06 |
| Insert, one row | 1.71 ms, 0.99 | 1.72 ms, 1.00 | 1.74 ms, 1.01 | 1.68 ms, 0.98 |
| Mapping, 1 row | 270 ns, 1.26 | 302 ns, 1.41 (error 14 ns) | 284 ns, 1.36 | 285 ns, 1.35 |
| Mapping, 100 rows | 7.09 us, 1.03 | 7.04 us, 1.01 | 6.96 us, 1.03 | 6.85 us, 0.98 |
| Mapping, 10,000 rows | 1.78 ms, 0.99 | 1.74 ms, 0.98 | 1.74 ms, 0.98 | 1.75 ms, 1.00 |
| `BulkInsert`, 10,000 rows | 23.1 ms, 1.01 | 22.7 ms, 0.96 | **31.4 ms, 1.38** | **29.1 ms, 1.36** |
| `BulkInsert`, 100,000 rows | 184 ms, 1.07 (error 118 ms) | 199 ms, 1.20 (error 134 ms) | 190 ms, 1.18 (error 380 ms) | 205 ms, 1.26 (error 294 ms) |
| `BulkInsert`, 1,000,000 rows | 1.54 s, 1.05 (error 86 ms) | 1.56 s, 1.08 (error 48 ms) | 1.15 s, 0.76 (error 84 ms) | 1.29 s, 0.87 (error 515 ms) |

The three `BulkInsert` rows come from these four full-suite passes. Two later passes of `BulkInsertBenchmarks` alone, with
one hand-written case more (see [Bulk insert](#bulk-insert)), measured 7.0 again: 29.3 and 30.9 ms at 10,000 rows
(ratios 1.31 and 1.24), 213 and 189 ms at 100,000 rows, 1.57 and 1.17 s at 1,000,000 rows (1.01 and 0.78). Those figures
are in that section and not in this table, and the two sets are not averaged.

Allocations are deterministic, so one value per build is enough where the passes agree. Where two values are
given, the passes differ.

| Case | 6.7.0 | 7.0 | Change |
| --- | ---: | ---: | ---: |
| List, 1 row | 6.54 KB | 7.00 KB | **+0.46 KB, +7.0%** |
| List, 100 rows | 21.74 KB | 22.20 KB | +0.46 KB, +2.1% |
| List, 10,000 rows | 1,664 KB | 1,665 KB | +0.05% |
| `QueryStream`, 1 row | 6.80 KB | 7.50 KB | **+0.70 KB, +10.3%** |
| `QueryStream`, 100 rows | 20.05 KB | 20.74 KB | +0.69 KB, +3.4% |
| `QueryStream`, 10,000 rows | 1,790 to 1,791 KB | 1,789 to 1,791 KB | none |
| By key (`QuerySingle`) | 7.48 KB | 7.88 KB | **+0.40 KB, +5.3%** |
| By key (`QueryKey`) | 8.34 KB | 9.13 KB | **+0.79 KB, +9.5%** |
| Insert, one row | 9.63 to 9.72 KB | 10.85 KB | **+1.13 to +1.22 KB, +12 to +13%** |
| Mapping, 1 / 100 / 10,000 rows | 1.26 KB / 19.55 KB / 1,898 KB | the same | none |
| `BulkInsert`, 10,000 rows | 7.45 MB | 6.92 MB (6.89 in pass 2) | -7% |
| `BulkInsert`, 100,000 rows | 71.16 MB | 68.66 MB | -3.5% |
| `BulkInsert`, 1,000,000 rows | 687 MB | 686 MB | none |

For the same calls, the hand-written ADO.NET baseline allocates 0.15 to 0.17 KB more with the 8.0.0 driver
(List 1 row 5.73 to 5.88 KB, by key 6.55 to 6.70 KB, insert 7.41 to 7.58 KB). So about 0.15 KB of each increase above is the driver's, and the library's own
share is what is left: +0.31 KB (List 1 and 100 rows), +0.55 KB (`QueryStream` 1 row), +0.25 KB (`QuerySingle`),
+0.64 KB (`QueryKey`) and +0.96 to +1.05 KB (Insert).

- **Time per call, end to end: no change is established.** The ratios of the end-to-end cases span 0.88 to 1.09
  for 6.7.0 and 0.91 to 1.07 for 7.0; the ranges overlap and neither version is above the other in every case.
  The two passes of one build differ by as much as the two builds do (7.0 `QuerySingle`: 0.95 and 1.07).
  `QueryStream` at 10,000 rows reads 0.97 in the first 7.0 pass against 0.88 in the first 6.7.0 pass, but 0.91
  against 0.91 in the second. These runs cannot resolve a difference under about 10 percent.
- **Allocation per call grew, and not per row.** **Regression.** Five cases are above 5 percent, in both passes
  of both versions (the figures hardly move between passes; Insert is 9.63 and 9.72 KB in 6.7.0): the 1-row list read (+7.0 percent), the 1-row
  stream (+10.3), `QuerySingle` (+5.3), `QueryKey` (+9.5) and Insert (+12 to +13). The 10,000-row reads are
  unchanged to 0.1 percent, so the increase is a fixed cost per call, 0.3 to 1.2 KB. In the 7.0 benchmark every
  cl2j.Database call goes through a session (`Sessions.Use(connection)`), and `QueryKey` and Insert through a table
  view as well, and those two grew the most (+0.79 and about +1.1 KB, against +0.4 to +0.5 KB for the calls on the
  session alone). That fits one allocation per session and one per view. No profile was taken, so it is a reading,
  not a finding.
- **`BulkInsert` at 10,000 rows is slower.** **Regression.** 31.4 and 29.1 ms in the two 7.0 passes, 23.1 and 22.7
  ms in the two 6.7.0 passes, with hand-written baselines of 21.4 to 23.6 ms: ratios of 1.38 and 1.36 against 1.01
  and 0.96, about 6 to 8 ms more per call. The first pass alone does not settle it (errors of 10.7 ms for 7.0 and
  4.3 ms for 6.7.0); in the second the errors are 3.1 and 2.7 ms and the ranges do not overlap. Two later passes of
  `BulkInsertBenchmarks` alone (see [Bulk insert](#bulk-insert)) agree: 29.3 and 30.9 ms. At 100,000 rows the errors
  (118 to 380 ms) are far larger than the difference (ratios 1.18 and 1.26 against 1.07 and 1.20), so nothing is
  established there. At 1,000,000 rows 7.0 is **faster** by the means in these four passes: 1.15 and 1.29 s against 1.54
  and 1.56 s, 0.76 and 0.87 of the baseline against 1.05 and 1.08. That is clear in the first pass (errors of 84 and 86
  ms) and only suggestive in the second (error of 515 ms for 7.0). The two later passes give 1.57 s (1.01, no gain, errors
  of 665 and 255 ms) and 1.17 s (0.78, clear), so the gain is in three of four 7.0 passes and not in one.
  At a million rows 7.0 shows no generation 1 or generation 2 collection in any pass (counters per 1,000 operations:
  43,000 generation 0, against 35,000, 12,000 and 1,000 for 6.7.0), which is consistent with the rows never being held
  at once; peak memory was not measured.

  **Cause of the 10,000-row cost, from a separate probe.** The code differs in two ways: 6.7.0 wrote a `DataTable` built
  beforehand with default options, while 7.0 streams the rows through a `DbDataReader` to `SqlBulkCopy`, inside an
  internal transaction when the connection has none, after one extra `SELECT @@TRANCOUNT` round trip
  (`SqlServerCommandBuilder.WriteBulkAsync`). The benchmark cannot tell them apart, so a throwaway probe program (not in the
  repository) wrote the same 10,000 rows into the same table with one factor changed at a time, the variants run
  interleaved in rotating order for 120 rounds after 30 warm-up rounds, in the same container and the same SqlClient as
  each build. Once warm, 7.0's `BulkInsert` costs about **3.2 ms** more than the hand-written copy at 10,000 rows (6.7.0:
  0.5 ms more): about 1.4 ms for reading the rows through a `DbDataReader` instead of a `DataTable`, about 1.2 ms for the
  internal transaction, and about 0.6 ms for the `SELECT @@TRANCOUNT` round trip and the rest. `EnableStreaming` makes no
  difference. In the first rounds of a new process the gap is larger, about 10 ms in the probe against 0.9 ms for
  6.7.0. It falls to about 4 ms with tiered compilation switched off and to about 3 ms once the JIT has promoted the
  code, which is consistent with JIT tiering of the reader path; no profile was taken. This benchmark, with one warm-up
  and five iterations in a new process, measures those first calls, which is why it reads 6 to 8 ms and not 3. A
  short-lived process pays them for real; a long-lived one pays about 3 ms per 10,000 rows. The probe ran on one
  machine and over a loopback connection; the transaction and the `SELECT @@TRANCOUNT` are round trips, so they would
  cost more on a real network, but the same amount for any number of rows.
- **The mapping suite is unchanged.** Same allocations to the digit; the 1-row ratio reads 1.26 and 1.41 for 6.7.0
  and 1.36 and 1.35 for 7.0, with 6.7.0's second pass noisy (error 14 ns).
- **The 7.0 cold start is about 2 ms longer.** **Regression.** See the next table.

Cold start (first `Query<T>` of a process, 11 processes, `--runs 11`), repeated four times in a row on the same
machine, each time 7.0 and 6.7.0, then both again with `--fallback`. The cell gives the median of the four medians,
with the lowest and highest of the four in brackets:

| Cold start | 6.7.0 | 7.0 | Change |
| --- | ---: | ---: | ---: |
| First call, generated reader | 15.5 ms (15.4 to 15.6) | 17.5 ms (17.1 to 17.7) | **+2.0 ms, +13%** |
| First call, run-time reader (`--fallback`) | 21.1 ms (21.0 to 21.2) | 23.5 ms (23.1 to 23.5) | **+2.4 ms, +11%** |
| Second call, generated reader | 1.5 ms (1.3 to 1.6) | 1.4 ms (1.2 to 1.5) | none |
| Second call, run-time reader | 1.6 ms (1.5 to 1.8) | 1.5 ms (1.4 to 1.5) | none |

The difference is the same in all four repeats (7.0 is above 6.7.0 by 1.6 to 2.1 ms for the generated reader),
and the single processes do not overlap much (7.0: 16.7 to 18.7 ms, 6.7.0: 14.7 to 16.3 ms). It is not the
driver: 6.7.0's cold start program rebuilt in a throwaway copy with Microsoft.Data.SqlClient 8.0.0 gave 15.5 to
15.6 ms (three runs) and 21.7 to 21.8 ms with the run-time reader (two runs), the same as with 6.1.8. So the 2 ms
sit in the first use of the library's 7.0 code path; what exactly was not profiled. The 6.7.0 figure is also 1.3
ms below the 16.8 ms of the cold start table above, measured on another day with .NET 10.0.15: compare
only the two columns of this table.

So, for 7.0 against 6.7.0 on SQL Server: no change in time per call that these runs can resolve, with three
exceptions that they do show: a fixed allocation cost per call of 0.3 to 1.2 KB, the 10,000-row `BulkInsert`, and
a cold start about 2 ms longer. A million-row `BulkInsert` is faster in three of the four passes of 7.0 that measured it, and equal in one. What they cannot show is a difference under
about 10 percent in time; cases that use a handler, a mapper or a table view other than the default were not
measured, and neither were MySQL and PostgreSQL.

## Bulk insert

`BulkInsertBenchmarks` and `DapperBulkInsertBenchmarks` insert many rows into an empty `Client` table.
Each iteration starts from a truncated table and freshly built objects (outside the measurement) and
checks the row count afterwards, so a partial insert cannot look fast. One operation takes up to
tens of seconds, so these suites use BenchmarkDotNet's `Monitoring` strategy: one invocation per
iteration, one warm-up and five iterations. The error bars are wide at 10,000 and 100,000 rows, and at a
million rows they range from 3 to 42 percent of the mean from one pass to another (in the two passes below, from 3 percent
on the hand-written baseline of pass 2 to 42 percent on `BulkInsert` in pass 1).

`BulkInsertBenchmarks` has two hand-written baselines. The first, `SqlBulkCopy` fed from a `DataTable` with the default
options, is the baseline of every ratio. The second is the same copy with `SqlBulkCopyOptions.UseInternalTransaction`,
which is what `BulkInsert` uses when the connection has no transaction, so that a copy that fails or is cancelled writes
nothing. The `DapperBulkInsertBenchmarks` suite has only the first.

Run them with a connection timeout long enough for a million rows (`SqlBulkCopy` and
`BulkInsert` both use it):

```bash
CL2J_BENCH_SQL="...;Connection Timeout=300" dotnet run -c Release --project benchmarks/cl2j.Database.Benchmarks -- --filter "*BulkInsert*"
```

### Results (same machine, 7.0)

These come from two passes of `BulkInsertBenchmarks` alone, run on 2026-12-26 after the full-suite passes of
[7.0 against 6.7.0](#70-against-670-default-job-two-passes-of-each), against a SQL Server container of their own, with
the default job and the default connection timeout (no `SqlBulkCopy` case took more than 2 seconds). Another project's tests
ran now and then in the same WSL: the CPU samples of the first pass (every 15 seconds) show 6 to 29 percent busy
on 32 logical cores, the benchmark included. A first attempt at pass 1 ran while those tests were building and running; its hand-written
baseline was noisy and its million-row case ran 1.5 to 1.9 s, so it was discarded and the pass repeated. The first
of the two passes is below, the second under it. The Dapper row is from the earlier run of its own suite.

| Method | Rows | Mean | Ratio | Allocated | Alloc ratio |
| --- | ---: | ---: | ---: | ---: | ---: |
| ADO.NET `SqlBulkCopy` (hand-written) | 10,000 | 22.4 ms | 1.00 | 7.07 MB | 1.00 |
| ADO.NET `SqlBulkCopy` (hand-written, in a transaction) | 10,000 | 25.1 ms | 1.12 | 7.07 MB | 1.00 |
| cl2j.Database `BulkInsert` | 10,000 | 29.3 ms | 1.31 | 6.91 MB | 0.98 |
| EF Core 10 (`AddRange` + `SaveChanges`) | 10,000 | 494 ms | 22.0 | 74.7 MB | 10.6 |
| Dapper (`ExecuteAsync` over the list, one transaction) | 10,000 | 6.03 s | 257 | 33.7 MB | 4.8 |
| ADO.NET `SqlBulkCopy` (hand-written) | 100,000 | 171 ms | 1.00 | 67.4 MB | 1.00 |
| ADO.NET `SqlBulkCopy` (hand-written, in a transaction) | 100,000 | 166 ms | 0.99 | 67.4 MB | 1.00 |
| cl2j.Database `BulkInsert` | 100,000 | 213 ms | 1.26 | 68.6 MB | 1.02 |
| EF Core 10 (`AddRange` + `SaveChanges`) | 100,000 | 3.41 s | 20.2 | 740 MB | 11.0 |
| ADO.NET `SqlBulkCopy` (hand-written) | 1,000,000 | 1.57 s | 1.00 | 649 MB | 1.00 |
| ADO.NET `SqlBulkCopy` (hand-written, in a transaction) | 1,000,000 | 1.58 s | 1.01 | 649 MB | 1.00 |
| cl2j.Database `BulkInsert` | 1,000,000 | 1.57 s | 1.01 | 686 MB | 1.06 |
| EF Core 10 (`AddRange` + `SaveChanges`) | 1,000,000 | 35.8 s | 22.9 | 7,349 MB | 11.3 |

Second pass (mean, ratio to the hand-written baseline of the same pass, error of the mean in brackets; the
allocations are the same to 0.1 MB):

| Method | 10,000 rows | 100,000 rows | 1,000,000 rows |
| --- | ---: | ---: | ---: |
| ADO.NET `SqlBulkCopy` (hand-written) | 25.6 ms, 1.03 (20.8 ms) | 179 ms, 1.01 (78 ms) | 1.51 s, 1.00 (43 ms) |
| ADO.NET `SqlBulkCopy` (hand-written, in a transaction) | 23.9 ms, 0.96 (2.2 ms) | 192 ms, 1.09 (110 ms) | 1.54 s, 1.01 (103 ms) |
| cl2j.Database `BulkInsert` | 30.9 ms, 1.24 (8.5 ms) | 189 ms, 1.07 (235 ms) | **1.17 s**, 0.78 (84 ms) |
| EF Core 10 (`AddRange` + `SaveChanges`) | 489 ms, 19.7 | 3.36 s, 19.0 | 33.6 s, 22.2 |

The Dapper row comes from its own suite, where the `SqlBulkCopy` baseline measured 24.54 ms (error 25 ms, so a
noisy baseline); its ratio is against that run. At 10,000 rows the error is 4.1 ms (pass 1) and 8.5 ms (pass 2) on
cl2j.Database's mean, and the hand-written baseline of pass 2 has one iteration of 35 ms among five that are 22.7 to
23.6 ms, which gives its mean of 25.6 ms and its error of 20.8 ms (the medians of the iterations are 22.5 and 23.6 ms
for the baseline, 25.2 and 23.6 ms for the copy in a transaction, 29.0 and 30.3 ms for `BulkInsert`). At 100,000
rows the errors (45 to 235 ms) are as large as the differences, so at that size the time column carries little
information; the allocation column does, and the million-row lines of pass 2 (errors of 3 to 7 percent). In pass 1 they
carry as little as the others: the errors there are 16 to 42 percent of the mean.

- **A million rows: faster than hand-written `SqlBulkCopy` in three of four passes of 7.0, equal in one.** Pass 2
  gives 1.17 s against 1.51 s (0.78, errors of 84 and 43 ms: clear). The two full-suite passes of 2026-12-26 gave 1.15
  and 1.29 s against 1.52 and 1.49 s. Pass 1 gives 1.57 s against 1.57 s (1.01, errors of 665 and 255 ms): its five
  iterations of `BulkInsert` ran 1.39 to 1.77 s, where pass 2 and the first full-suite pass ran 1.12 to 1.21 s (1.14 to 1.43 s in
  the second full-suite pass), and why that pass was slower was not found. 6.7.0 measured 1.54 and 1.56 s, 5 to 8
  percent slower than the baseline. What differs is that the hand-written baseline builds a million-row `DataTable`
  first, and 7.0 streams the rows to `SqlBulkCopy` as it reads them: the counters of every pass show no generation 1
  or generation 2 collection for `BulkInsert`, where the baseline shows 16,000 and 1,000 per 1,000 operations. The gap
  was not profiled, and peak memory was not measured. Allocation is 0.97 to 1.06 of the baseline's across the three
  sizes; it was not profiled.
- **At 10,000 rows 7.0 is slower than 6.7.0**: 29.3 and 30.9 ms here, 31.4 and 29.1 ms in the full-suite passes, against
  23.1 and 22.7 ms for 6.7.0 (the hand-written baseline was 21.4 to 25.6 ms in the six passes). A separate probe
  measured the cause: see [7.0 against 6.7.0](#70-against-670-default-job-two-passes-of-each).
- **What the transaction buys, and what it costs.** `BulkInsert` gives `SqlBulkCopy` a transaction of its own when the
  connection has none, so that a copy that fails or is cancelled writes nothing. The hand-written baseline has none,
  which is why the benchmark has the second hand-written case, with `SqlBulkCopyOptions.UseInternalTransaction`, as the
  like-for-like baseline (the first stays the baseline of every ratio, so that older figures remain comparable). At
  10,000 rows it costs 25.1 and 23.9 ms against 22.4 and 25.6 ms without (about 1.2 to 1.4 ms in the probe described in [7.0 against 6.7.0](#70-against-670-default-job-two-passes-of-each)); at 100,000
  and 1,000,000 rows the two are within the errors. What it buys was measured in the probe: a copy of 100,000 rows
  cancelled 10 to 40 ms after it started left 10,000 to 61,000 rows through a `DataTable` with the default options,
  which is the 6.7.0 path, and 4,400 to 26,000 rows through a reader with the default options, and no row with the
  internal transaction. A source that throws leaves no row either way, because the whole copy is one batch.
- **EF Core** batches multi-row `INSERT` statements and tracks every entity: 19 to 23 times slower,
  and 7.3 GB allocated for a million rows. Its bulk extensions are third-party packages, and some of
  them are commercial.
- **Dapper** has no bulk API of its own (Dapper Plus is a commercial add-on). Passing a list to
  `ExecuteAsync` runs one `INSERT` per item: 6.0 seconds for 10,000 rows even in one transaction, so a
  million rows would take about 10 minutes if the time stays linear (100 times 6.03 s). It was not
  measured at that size.
