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

cl2j.Database 6.7.0, BenchmarkDotNet 0.15.8 (default job for the end-to-end suites), .NET 10.0.15
(SDK 10.0.115), Microsoft.Data.SqlClient 6.1.8, EF Core
10.0.15, Dapper 2.1.100, SQL Server 2022 (`mcr.microsoft.com/mssql/server:2022-latest`) in Docker, on
Ubuntu 26.04 in WSL 2, Release build. Measured on 2026-12-03.

**Caveat.** One run per table, on a single AMD Ryzen 9 9950X workstation (32 logical cores), inside
WSL 2, with SQL Server in a Docker container on the same machine, and other work running on it. Loopback
networking is far faster than a real network, so the database round trip is smaller here than in
any deployment. Read the numbers as relative (ratio and allocations), not absolute, and re-run on
your own setup before drawing a conclusion.

### List: select all rows

**1 row**

| Method | Mean | Ratio | Allocated | Alloc ratio |
| --- | ---: | ---: | ---: | ---: |
| ADO.NET (hand-written) | 681 us | 1.00 | 5.73 KB | 1.00 |
| cl2j.Database (`Query`) | 736 us | 1.08 | 6.54 KB | 1.14 |
| cl2j.Database (`QueryStream`) | 697 us | 1.02 | 6.80 KB | 1.19 |
| Dapper | 682 us | 1.00 | 6.76 KB | 1.18 |
| EF Core 10 (LINQ) | 852 us | 1.25 | 73.84 KB | 12.88 |
| EF Core 10 (raw SQL) | 875 us | 1.28 | 80.31 KB | 14.00 |

**100 rows**

| Method | Mean | Ratio | Allocated | Alloc ratio |
| --- | ---: | ---: | ---: | ---: |
| ADO.NET (hand-written) | 765 us | 1.00 | 17.94 KB | 1.00 |
| cl2j.Database (`Query`) | 752 us | 0.98 | 21.74 KB | 1.21 |
| cl2j.Database (`QueryStream`) | 768 us | 1.00 | 20.05 KB | 1.12 |
| Dapper | 766 us | 1.00 | 27.38 KB | 1.53 |
| EF Core 10 (LINQ) | 920 us | 1.20 | 104.61 KB | 5.83 |
| EF Core 10 (raw SQL) | 926 us | 1.21 | 111.08 KB | 6.19 |

**10,000 rows**

| Method | Mean | Ratio | Allocated | Alloc ratio |
| --- | ---: | ---: | ---: | ---: |
| ADO.NET (hand-written) | 4.74 ms | 1.00 | 1,732 KB | 1.00 |
| cl2j.Database (`Query`) | 4.94 ms | 1.04 | 1,664 KB | 0.96 |
| cl2j.Database (`QueryStream`) | 4.72 ms | 1.00 | 1,790 KB | 1.03 |
| Dapper | 5.67 ms | 1.20 | 2,227 KB | 1.29 |
| EF Core 10 (LINQ) | 6.49 ms | 1.37 | 3,692 KB | 2.13 |
| EF Core 10 (raw SQL) | 6.72 ms | 1.42 | 3,699 KB | 2.14 |

`QueryStream` reads the same rows and hands them over one at a time instead of building a list. Its
total allocation is close to `Query`'s, higher in two cases and lower in one: 6.80 against 6.54 KB at
1 row, 20.05 against 21.74 KB at 100 rows, and 1,790 against 1,664 KB at 10,000 rows (about 8 percent
more). The cause of the
differences was not profiled. What the code does differently is that no list of 10,000 rows is ever
held, and this run's counters agree: at 10,000 rows `QueryStream` shows no generation 1 or
generation 2 collection, where `Query` shows 125 and 39 per 1,000 operations. Peak memory was not
measured.

### By key: one row, parameterized

The hand-written baseline of this pass was noisy (830 us, StdDev 145 us), so every ratio below is about
0.92, including Dapper's: read it as noise, not as cl2j.Database being faster than hand-written code. The
cl2j-only passes in [the version comparison](#670-steady-state-against-662-and-the-code-before-the-extensibility-work)
have a quiet baseline, and there `QuerySingle` sits at 0.98 to 1.05 of it.

| Method | Mean | Ratio | Allocated | Alloc ratio |
| --- | ---: | ---: | ---: | ---: |
| ADO.NET (hand-written) | 830 us | 1.00 | 6.52 KB | 1.00 |
| cl2j.Database (QuerySingle, SQL) | 744 us | 0.92 | 7.48 KB | 1.15 |
| cl2j.Database (QueryKey) | 745 us | 0.92 | 8.34 KB | 1.28 |
| Dapper | 743 us | 0.92 | 7.80 KB | 1.20 |
| EF Core 10 (LINQ) | 911 us | 1.12 | 76.21 KB | 11.69 |
| EF Core 10 (raw SQL) | 875 us | 1.08 | 81.96 KB | 12.57 |

### Insert: one row

| Method | Mean | Ratio | Allocated | Alloc ratio |
| --- | ---: | ---: | ---: | ---: |
| ADO.NET (hand-written) | 2.07 ms | 1.00 | 7.41 KB | 1.00 |
| cl2j.Database | 2.08 ms | 1.01 | 9.64 KB | 1.30 |
| Dapper | 1.94 ms | 0.94 | 8.16 KB | 1.10 |
| EF Core 10 (Add + SaveChanges) | 2.10 ms | 1.02 | 83.57 KB | 11.28 |

### Mapping only (no database)

This table comes from a mapping-only run. The mapping suite also ran inside the full run, but its
100-row cl2j case was noisy there (error of 2.2 us on 10.2 us), so the quiet run is shown.

| Method | Rows | Mean | Ratio | Allocated | Alloc ratio |
| --- | ---: | ---: | ---: | ---: | ---: |
| Hand-written mapping | 1 | 228 ns | 1.00 | 1.05 KB | 1.00 |
| cl2j.Database `Read<T>` | 1 | 295 ns | 1.30 | 1.26 KB | 1.20 |
| Dapper `Parse<T>` | 1 | 362 ns | 1.59 | 1.12 KB | 1.07 |
| Hand-written mapping | 100 | 7.24 us | 1.00 | 19.34 KB | 1.00 |
| cl2j.Database `Read<T>` | 100 | 7.36 us | 1.02 | 19.55 KB | 1.01 |
| Dapper `Parse<T>` | 100 | 7.11 us | 0.98 | 19.41 KB | 1.00 |
| Hand-written mapping | 10,000 | 1.89 ms | 1.00 | 1,898 KB | 1.00 |
| cl2j.Database `Read<T>` | 10,000 | 1.86 ms | 0.98 | 1,898 KB | 1.00 |
| Dapper `Parse<T>` | 10,000 | 1.80 ms | 0.95 | 1,898 KB | 1.00 |

### Reading the results

- Against a real server, cl2j.Database is within 8 percent of the hand-written loop for lists from 1 to
  10,000 rows (ratios 1.08, 0.98 and 1.04, with error bars of a few percent); the round trip dominates.
  The by-key and insert rows show a fixed cost of roughly 1.1 to 1.3 times the hand-written allocations
  for both mappers.
- EF Core allocates 6 to 14 times as much on small reads (5.83 to 14.00 times at 1 and 100 rows, by
  key and insert), because a context, a query pipeline and result materialisation are built per call;
  at 10,000 rows it is 2.1 times. Its time overhead is 20 to 42 percent on the list reads (1.20 to 1.42).
  The by-key ratios (1.08 and 1.12) are not reliable, because the baseline of that pass was noisy,
  and the insert ratio is 1.02.
- Without the network, the mapper itself is at parity with Dapper and hand-written code from about
  100 rows (cl2j.Database and Dapper: 1.02 and 0.98 at 100 rows, 0.98 and 0.95 at 10,000). Only at a single row does
  cl2j.Database's fixed per-call cost show: 67 ns more than hand-written code in the mapping-only
  run, and 73 and 84 ns in the other two passes of 6.7.0. A real round trip of hundreds of
  microseconds makes it invisible.
- The default job's `Error` values are a few percent, but the suites are measured one after the
  other and the hand-written baseline itself moves by 10 to 15 percent between passes (one-row
  read 681 to 764 us, 10,000 rows 4.74 to 5.44 ms, over six passes). Differences of that size between
  cl2j.Database, Dapper and ADO.NET in the end-to-end tables are not significant.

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

### 6.7.0 steady state against 6.6.2 and the code before the extensibility work

Question: did the 6.7.0 extensibility work (custom type handlers, #86, the type mapper, #151, and table
views, #152) slow down an entity that uses none of it?

Three builds were measured, in one SQL Server container, with the default job and with each case
paired with its own hand-written ADO.NET baseline (the same code in every pass):

- **6.6.2**, the published package (`CL2J_DB_VERSION=6.6.2`), two passes;
- **pre-#86**, the release branch at c13bd49, just before custom type handlers, two passes;
- **6.7.0**, this repository's source at 518397d: the full run behind the tables above, and a second,
  cl2j-only pass.

Run order: 6.7.0 (full run), 6.6.2, pre-#86, pre-#86, 6.6.2, 6.7.0 (second pass). Each cell gives the mean,
then the ratio to the hand-written baseline of the same pass. The mapping cases need no server; for
6.7.0 they come from the mapping-only run behind the Mapping table above and from the second pass,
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
of the second run, the generated one in all 9 of the first. The run-time reader was switched on by a throwaway module initializer that set the `cl2j.Database.DisableGeneratedReaders`
switch; that initializer is not part of the repository. An application turns the switch on as described in
[Turning the generated readers off](../cl2j.Database/docs/row-reader.md#turning-the-generated-readers-off). The same experiment can be done with the
switch in the runtimeconfig, for example with a `RuntimeHostConfigurationOption` item for
`cl2j.Database.DisableGeneratedReaders` set to `true`.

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
| ADO.NET `SqlBulkCopy` (hand-written) | 10,000 | 22.9 ms | 1.00 | 7.07 MB | 1.00 |
| cl2j.Database `BulkInsert` | 10,000 | 25.1 ms | 1.09 | 7.45 MB | 1.05 |
| EF Core 10 (`AddRange` + `SaveChanges`) | 10,000 | 477 ms | 20.8 | 74.0 MB | 10.5 |
| Dapper (`ExecuteAsync` over the list, one transaction) | 10,000 | 6.21 s | 257 | 32.5 MB | 4.6 |
| ADO.NET `SqlBulkCopy` (hand-written) | 100,000 | 189 ms | 1.04 | 67.4 MB | 1.00 |
| cl2j.Database `BulkInsert` | 100,000 | 191 ms | 1.05 | 71.2 MB | 1.06 |
| EF Core 10 (`AddRange` + `SaveChanges`) | 100,000 | 3.58 s | 19.8 | 734 MB | 10.9 |
| ADO.NET `SqlBulkCopy` (hand-written) | 1,000,000 | 1.57 s | 1.00 | 649 MB | 1.00 |
| cl2j.Database `BulkInsert` | 1,000,000 | **1.62 s** | 1.04 | 687 MB | 1.06 |
| EF Core 10 (`AddRange` + `SaveChanges`) | 1,000,000 | 37.0 s | 23.6 | 7,285 MB | 11.2 |

The Dapper row comes from its own suite, where the `SqlBulkCopy` baseline measured 24.17 ms; its ratio
is against that run. At 10,000 and 100,000 rows the error is as large as the difference (the
100,000-row baseline reads 189 ms with an error of 189 ms), so only the allocation column and the
million-row lines carry information.

- **A million rows in about 1.6 seconds**, about 4 percent slower than hand-written `SqlBulkCopy` (1.62
  against 1.57 s), from one call on a plain list. That 56 ms gap is about as large as the error of the
  two measurements (38 and 54 ms), so it is at the limit of what this run can resolve. The 6 percent
  extra allocation is the `DataTable` `BulkInsert` builds from the attributes; the hand-written baseline
  builds the same table by hand.
- **EF Core** batches multi-row `INSERT` statements and tracks every entity: 20 to 24 times slower,
  and 7 GB allocated for a million rows. Its bulk extensions are third-party packages, and some of
  them are commercial.
- **Dapper** has no bulk API of its own (Dapper Plus is a commercial add-on). Passing a list to
  `ExecuteAsync` runs one `INSERT` per item: 6.2 seconds for 10,000 rows even in one transaction, so a
  million rows would take about 10 minutes if the time stays linear (100 times 6.21 s). It was not
  measured at that size.
