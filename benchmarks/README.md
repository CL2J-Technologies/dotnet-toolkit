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
| `BulkInsertBenchmarks` | insert 10,000 / 100,000 / 1,000,000 rows into an empty table | cl2j `BulkInsert`, hand-written `SqlBulkCopy` (baseline), EF Core `AddRange` + `SaveChangesAsync` |
| `DapperBulkInsertBenchmarks` | insert 10,000 rows | Dapper `ExecuteAsync` over the list in one transaction, hand-written `SqlBulkCopy` |

The mapping suite isolates the library's own overhead, which the network round trip hides in the
three end-to-end suites. EF Core cannot take part in it: it builds its own readers and has no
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

- **Cold start.** BenchmarkDotNet measures steady state after warm-up, so the one-off cost of a
  process's first read is excluded from every table below. `cl2j.Database.ColdStart` measures it
  separately: see [Cold start](#cold-start).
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

The whole run takes about 6 minutes. The three end-to-end suites use BenchmarkDotNet's
`ShortRun` job (1 launch, 3 warm-ups, 3 iterations) to stay in that budget; the mapping suite,
which is quiet, uses 3 warm-ups and 15 iterations. Treat the `Error` column of the end-to-end
results as real: with three iterations, differences of a few percent are noise. Set
`CL2J_BENCH_JOB=default` to run the end-to-end suites with BenchmarkDotNet's default job instead:
it takes longer (about 20 minutes for everything, bulk insert included) and gives much tighter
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

cl2j.Database 6.7.0, BenchmarkDotNet 0.15.8 (default job for the end-to-end suites), .NET 10.0.15,
Microsoft.Data.SqlClient 6.1.8, EF Core 10.0.15, Dapper 2.1.100, SQL Server 2022
(`mcr.microsoft.com/mssql/server:2022-latest`) in Docker, Release build.

**Caveat.** One run, on a single AMD Ryzen 9 9950X workstation (32 logical cores), inside WSL 2
(Ubuntu), with SQL Server in a Docker container on the same machine, and other work running on it. Loopback
networking is far faster than a real network, so the database round trip is smaller here than in
any deployment. Read the numbers as relative (ratio and allocations), not absolute, and re-run on
your own setup before drawing a conclusion.

### List: select all rows

| Method | Rows | Mean | Ratio | Allocated | Alloc ratio |
| --- | ---: | ---: | ---: | ---: | ---: |
| ADO.NET (hand-written) | 1 | 716 us | 1.00 | 5.73 KB | 1.00 |
| cl2j.Database | 1 | 758 us | 1.06 | 6.54 KB | 1.14 |
| cl2j.Database (`QueryStream`) | 1 | 712 us | 0.99 | 6.80 KB | 1.19 |
| Dapper | 1 | 721 us | 1.01 | 6.76 KB | 1.18 |
| EF Core 10 (LINQ) | 1 | 845 us | 1.18 | 73.84 KB | 12.88 |
| EF Core 10 (raw SQL) | 1 | 882 us | 1.23 | 80.31 KB | 14.00 |
| ADO.NET (hand-written) | 100 | 784 us | 1.00 | 17.94 KB | 1.00 |
| cl2j.Database | 100 | 710 us | 0.90 | 21.74 KB | 1.21 |
| cl2j.Database (`QueryStream`) | 100 | 785 us | 1.00 | 20.05 KB | 1.12 |
| Dapper | 100 | 746 us | 0.95 | 27.38 KB | 1.53 |
| EF Core 10 (LINQ) | 100 | 888 us | 1.13 | 104.61 KB | 5.83 |
| EF Core 10 (raw SQL) | 100 | 914 us | 1.17 | 111.08 KB | 6.19 |
| ADO.NET (hand-written) | 10,000 | 4.97 ms | 1.00 | 1,732 KB | 1.00 |
| cl2j.Database | 10,000 | 4.87 ms | 0.98 | 1,664 KB | 0.96 |
| cl2j.Database (`QueryStream`) | 10,000 | 4.49 ms | 0.90 | 1,789 KB | 1.03 |
| Dapper | 10,000 | 5.92 ms | 1.19 | 2,228 KB | 1.29 |
| EF Core 10 (LINQ) | 10,000 | 6.18 ms | 1.24 | 3,693 KB | 2.13 |
| EF Core 10 (raw SQL) | 10,000 | 6.51 ms | 1.31 | 3,700 KB | 2.14 |

`QueryStream` reads the same rows and hands them over one at a time instead of building a list. Its
total allocation is close to `Query`'s, higher in two cases and lower in one: 6.80 against 6.54 KB at 1 row, 20.05 against 21.74 KB
at 100 rows, and 1,789 against 1,664 KB at 10,000 rows (about 7 percent more). The cause of the
differences was not profiled. What the code does differently is that no list of 10,000 rows is ever
held, and this run's counters agree: at 10,000 rows `QueryStream` shows no generation 1 or
generation 2 collection, where `Query` shows 125 and 39 per 1,000 operations. Peak memory was not
measured.

### By key: one row, parameterized

| Method | Mean | Ratio | Allocated | Alloc ratio |
| --- | ---: | ---: | ---: | ---: |
| ADO.NET (hand-written) | 716 us | 1.00 | 6.55 KB | 1.00 |
| cl2j.Database (QuerySingle, SQL) | 767 us | 1.07 | 7.52 KB | 1.15 |
| cl2j.Database (QueryKey) | 744 us | 1.04 | 8.34 KB | 1.27 |
| Dapper | 714 us | 1.00 | 7.80 KB | 1.19 |
| EF Core 10 (LINQ) | 880 us | 1.23 | 76.21 KB | 11.63 |
| EF Core 10 (raw SQL) | 862 us | 1.20 | 81.96 KB | 12.50 |

### Insert: one row

| Method | Mean | Ratio | Allocated | Alloc ratio |
| --- | ---: | ---: | ---: | ---: |
| ADO.NET (hand-written) | 1.94 ms | 1.00 | 7.41 KB | 1.00 |
| cl2j.Database | 1.80 ms | 0.93 | 9.63 KB | 1.30 |
| Dapper | 1.87 ms | 0.96 | 8.16 KB | 1.10 |
| EF Core 10 (Add + SaveChanges) | 2.03 ms | 1.04 | 83.53 KB | 11.27 |

### Mapping only (no database)

| Method | Rows | Mean | Ratio | Allocated | Alloc ratio |
| --- | ---: | ---: | ---: | ---: | ---: |
| Hand-written mapping | 1 | 232 ns | 1.00 | 1.05 KB | 1.00 |
| cl2j.Database `Read<T>` | 1 | 304 ns | 1.31 | 1.26 KB | 1.20 |
| Dapper `Parse<T>` | 1 | 368 ns | 1.58 | 1.12 KB | 1.07 |
| Hand-written mapping | 100 | 7.66 us | 1.00 | 19.34 KB | 1.00 |
| cl2j.Database `Read<T>` | 100 | 7.67 us | 1.00 | 19.55 KB | 1.01 |
| Dapper `Parse<T>` | 100 | 7.11 us | 0.93 | 19.41 KB | 1.00 |
| Hand-written mapping | 10,000 | 1.97 ms | 1.00 | 1,898 KB | 1.00 |
| cl2j.Database `Read<T>` | 10,000 | 1.91 ms | 0.97 | 1,898 KB | 1.00 |
| Dapper `Parse<T>` | 10,000 | 1.85 ms | 0.94 | 1,898 KB | 1.00 |

### Reading the results

- Against a real server, cl2j.Database and Dapper are within noise of each other and of the
  hand-written loop for lists; the round trip dominates. The by-key and insert rows show a fixed
  cost of roughly 1.1 to 1.3 times the hand-written allocations for both mappers.
- EF Core allocates 6 to 14 times as much on small reads, because a context, a query pipeline and
  result materialisation are built per call. Its time overhead is about 13 to 31 percent here.
- Without the network, the mapper itself is at parity with Dapper and hand-written code from about
  100 rows. Only at a single row does cl2j.Database's fixed per-call cost show (about 70 ns more than
  hand-written code), which a real round trip of hundreds of microseconds makes invisible.
- The default job's `Error` values are a few percent, but the suites are measured one after the
  other and the hand-written baseline itself moves by 5 percent or more between them (716 to 749 us
  for the same one-row read). Differences of that size between cl2j.Database, Dapper and ADO.NET in
  the end-to-end tables are not significant.

## Comparing cl2j.Database versions

The same benchmark code can run against a published package instead of this repository's source:

```bash
CL2J_DB_VERSION=4.1.1 CL2J_BENCH_JOB=default dotnet run -c Release --project benchmarks/cl2j.Database.Benchmarks -- --filter "*Mapping*"
```

`CL2J_DB_VERSION` swaps the project references for `cl2j.Database` and `cl2j.Database.SqlServer` at that
version (4.1.1 and 5.0.0 compile against the benchmarks unchanged). `CL2J_BENCH_JOB=default` switches
the end-to-end suites from `ShortRun` to BenchmarkDotNet's default job, which gives tight error bars.

### Was there a read regression? (one run, same machine as above)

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

### 6.6.2 against 6.7.0 (default job, one session)

6.7.0 generates the row reader at build time instead of compiling it with Roslyn on the first read.
Both versions were measured in the same session, against the same SQL Server container: 6.7.0 is
this repository's source, and 6.6.2 is the published package (`CL2J_DB_VERSION=6.6.2`, the cl2j
cases and the hand-written baseline). Each cell gives the mean time, then the allocations.

| Case | cl2j 6.6.2 | cl2j 6.7.0 |
| --- | ---: | ---: |
| List, 1 row | 735 us, 6.49 KB | 758 us, 6.54 KB |
| List, 100 rows | 762 us, 21.70 KB | 710 us, 21.74 KB |
| List, 10,000 rows | 5.16 ms, 1,664 KB | 4.87 ms, 1,664 KB |
| By key (`QuerySingle`) | 694 us, 7.48 KB | 767 us, 7.52 KB |
| By key (`QueryKey`) | 731 us, 8.29 KB | 744 us, 8.34 KB |
| Insert, one row | 1.88 ms, 9.63 KB | 1.80 ms, 9.63 KB |
| Mapping, 1 row | 326 ns, 1.21 KB | 304 ns, 1.26 KB |
| Mapping, 100 rows | 7.69 us, 19.51 KB | 7.67 us, 19.55 KB |
| Mapping, 10,000 rows | 2.11 ms, 1,898 KB | 1.91 ms, 1,898 KB |

- **No steady-state time difference is established.** The differences run from 10 percent faster to
  10 percent slower, in both directions, and the hand-written ADO.NET baseline, which is the same
  code in both passes, moves by up to 9 percent between them. `QuerySingle` reads 694 us on 6.6.2
  and 767 us on 6.7.0 (+10.5 percent, outside its error) while the baseline moved the other way;
  the re-run below shows that gap does not reproduce. Insert is a second check: it does not go
  through the reader (9.63 KB in both versions) and it still differs by 4 percent. These runs cannot
  resolve a difference under about 10 percent.
- **Allocations are deterministic, and 6.7.0 allocates 0.04 to 0.05 KB more per call** (under 1
  percent of an end-to-end read, 4 percent of the one-row mapping case). Nothing changes per row:
  the 10,000-row figures are identical.
- **The measured gain is at start-up.** The first read of a type in a process no longer compiles
  anything:

| Cold start (first `Query<T>`, 11 processes) | Median | Range | Second call, median |
| --- | ---: | ---: | ---: |
| 6.6.2, reader compiled with Roslyn | 917 ms | 839 to 1,096 ms | 2.4 ms |
| 6.7.0, generated reader | 15.9 ms | 15.6 to 18.0 ms | 1.9 ms |
| 6.7.0, run-time reader (`DisableGeneratedReadersSwitch`) | 23.2 ms | 21.7 to 25.5 ms | 2.1 ms |

The first call is timed on an open connection, after a `SELECT 1`. It includes running the query (a
computed 100-row, six-column result) and everything else the process does for the first time on that
path; how the 16 ms splits between those and cl2j.Database was not measured. A first pass of the
6.7.0 lines gave 17.2 ms and 23.3 ms. The run-time reader, which is the fallback for a type the
generator cannot handle, builds an expression tree on the first read and costs about 7 ms more
than the generated one.

### Re-run of the steady-state comparison

Because of the `QuerySingle` gap above, the List and By key suites were run again (default job, a
new container, the same two builds, cl2j cases and the hand-written baseline), in the order 6.7.0,
6.6.2, 6.6.2, 6.7.0. Each cell gives the mean and the ratio to the hand-written baseline of that pass.

| Case | 6.7.0, pass 1 | 6.6.2, pass 1 | 6.6.2, pass 2 | 6.7.0, pass 2 |
| --- | ---: | ---: | ---: | ---: |
| By key (`QuerySingle`) | 768 us, 0.98 | 730 us, 1.05 | 725 us, 0.99 | 684 us, 0.98 |
| By key (`QueryKey`) | 776 us, 0.99 | 754 us, 1.08 | 728 us, 0.99 | 709 us, 1.02 |
| List, 1 row | 732 us, 0.98 | 736 us, 0.98 | 746 us, 1.09 | 729 us, 1.02 |
| List, 100 rows | 785 us, 1.02 | 770 us, 0.98 | 787 us, 1.03 | 738 us, 1.01 |
| List, 10,000 rows | 4.98 ms, 0.98 | 5.14 ms, 0.95 | 5.06 ms, 0.97 | 5.13 ms, 1.05 |

The `QuerySingle` gap does not reproduce, and the same 6.7.0 build differs by 12 percent between its
two passes (768 and 684 us). Neither version is faster than the other in these runs.

## Bulk insert

`BulkInsertBenchmarks` and `DapperBulkInsertBenchmarks` insert many rows into an empty `Client` table.
Each iteration starts from a truncated table and freshly built objects (outside the measurement) and
checks the row count afterwards, so a partial insert cannot look fast. One operation takes up to
tens of seconds, so these suites use BenchmarkDotNet's `Monitoring` strategy: one invocation per
iteration, one warm-up and five iterations. The error bars at 10,000 and 100,000 rows are wide; at a
million rows they are within 4 percent.

Run them with a connection timeout long enough for a million rows (`SqlBulkCopy` and
`BulkInsert` both use it):

```bash
CL2J_BENCH_SQL="...;Connection Timeout=300" dotnet run -c Release --project benchmarks/cl2j.Database.Benchmarks -- --filter "*BulkInsert*"
```

### Results (same machine, 6.7.0)

| Method | Rows | Mean | Ratio | Allocated | Alloc ratio |
| --- | ---: | ---: | ---: | ---: | ---: |
| ADO.NET `SqlBulkCopy` (hand-written) | 10,000 | 27.3 ms | 1.00 | 7.07 MB | 1.00 |
| cl2j.Database `BulkInsert` | 10,000 | 26.6 ms | 0.98 | 7.45 MB | 1.05 |
| EF Core 10 (`AddRange` + `SaveChanges`) | 10,000 | 478 ms | 17.5 | 74.0 MB | 10.5 |
| Dapper (`ExecuteAsync` over the list, one transaction) | 10,000 | 7.16 s | 290 | 32.5 MB | 4.6 |
| ADO.NET `SqlBulkCopy` (hand-written) | 100,000 | 201 ms | 1.04 | 67.4 MB | 1.00 |
| cl2j.Database `BulkInsert` | 100,000 | 231 ms | 1.20 | 71.2 MB | 1.06 |
| EF Core 10 (`AddRange` + `SaveChanges`) | 100,000 | 3.78 s | 19.6 | 734 MB | 10.9 |
| ADO.NET `SqlBulkCopy` (hand-written) | 1,000,000 | 1.61 s | 1.00 | 649 MB | 1.00 |
| cl2j.Database `BulkInsert` | 1,000,000 | **1.70 s** | 1.05 | 687 MB | 1.06 |
| EF Core 10 (`AddRange` + `SaveChanges`) | 1,000,000 | 39.2 s | 24.3 | 7,285 MB | 11.2 |

The Dapper row comes from its own suite, where the `SqlBulkCopy` baseline measured 24.7 ms; its ratio
is against that run. At 10,000 and 100,000 rows the error is as large as the difference, so
only the allocation column and the million-row line carry information.

- **A million rows in about 1.7 seconds**, about 5 percent slower than hand-written `SqlBulkCopy`, from one
  call on a plain list. The 6 percent extra allocation is the `DataTable` `BulkInsert` builds from
  the attributes; the hand-written baseline builds the same table by hand.
- **EF Core** batches multi-row `INSERT` statements and tracks every entity: 18 to 24 times slower,
  and 7 GB allocated for a million rows. Its bulk extensions are third-party packages, and some of
  them are commercial.
- **Dapper** has no bulk API of its own (Dapper Plus is a commercial add-on). Passing a list to
  `ExecuteAsync` runs one `INSERT` per item: 7 seconds for 10,000 rows even in one transaction, so a
  million rows would take about 12 minutes. It was not measured at that size.
