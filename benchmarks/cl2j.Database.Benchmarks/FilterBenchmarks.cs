// Left out of a version comparison with a 6.x package (CL2J_DB_VERSION): its connection extensions
// have no Exists(filter).
#if !CL2J_PACKAGE
using System.Data;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using cl2j.Database.Benchmarks.Models;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using static cl2j.Database.Benchmarks.BenchmarkSettings;

namespace cl2j.Database.Benchmarks;

/// <summary>
/// Ask whether a row matches a filter, or for the first one, on a column that is neither a key nor
/// indexed. The table keeps its size; <see cref="Matches"/> says how many of its rows match, spread
/// evenly, so that a single match is the last row. Every contender asks the server for one row.
/// </summary>
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
[CategoriesColumn]
public class FilterBenchmarks : SqlBenchmarkBase
{
    private const string ExistsCategory = "Exists";
    private const string SingleCategory = "QuerySingle";

    private const int Rows = 200_000;

    // No generated row has a negative balance, so this one marks the rows that match.
    private const decimal Marker = -1;

    private const string ExistsSql = "SELECT TOP (1) 1 FROM [Client] WHERE [Balance]=@Balance";
    private const string SingleSql = "SELECT TOP (1) [Id], [Name], [Balance], [Active], [CreatedOn] FROM [Client] WHERE [Balance]=@Balance";

    [Params(1, 1_000, 100_000)]
    public int Matches { get; set; }

    [GlobalSetup]
    public async Task Setup()
    {
        await PrepareTable(0);
        var step = Rows / Matches;
        var clients = GenerateClients(Rows);
        for (var i = step; i <= Rows; i += step)
            clients[i - 1].Balance = Marker;

        await using (var connection = await OpenAsync())
        {
            await Sessions.Use(connection).Table<Client>().BulkInsert(clients);
            Check(await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM [Client] WHERE [Balance]=@Marker", new { Marker }) == Matches, "matching rows");
        }

        Check(await ExistsAdoNet() && await ExistsCl2j() && await ExistsDapper() && await ExistsEf(), "exists");
        Check((await SingleAdoNet())?.Balance == Marker && (await SingleCl2j())?.Balance == Marker
            && (await SingleDapper())?.Balance == Marker && (await SingleEf())?.Balance == Marker, "single row");
    }

    [GlobalCleanup]
    public Task Cleanup() => DropTable();

    [BenchmarkCategory(ExistsCategory)]
    [Benchmark(Baseline = true, Description = "ADO.NET (hand-written)")]
    public async Task<bool> ExistsAdoNet()
    {
        await using var connection = await OpenAsync();
        await using var cmd = Command(connection, ExistsSql);
        return await cmd.ExecuteScalarAsync() is not null;
    }

    [BenchmarkCategory(ExistsCategory)]
    [Benchmark(Description = "cl2j.Database (Exists)")]
    public async Task<bool> ExistsCl2j()
    {
        await using var connection = await OpenAsync();
        return await Sessions.Use(connection).Table<Client>().Exists(new { Balance = Marker });
    }

    [BenchmarkCategory(ExistsCategory)]
    [Benchmark(Description = "Dapper")]
    public async Task<bool> ExistsDapper()
    {
        await using var connection = await OpenAsync();
        return await connection.ExecuteScalarAsync<int?>(ExistsSql, new { Balance = Marker }) is not null;
    }

    [BenchmarkCategory(ExistsCategory)]
    [Benchmark(Description = "EF Core 10 (AnyAsync)")]
    public async Task<bool> ExistsEf()
    {
        // A variable, so that EF Core sends a parameter: it writes a constant into the statement.
        var marker = Marker;
        await using var context = new BenchContext(EfOptions);
        return await context.Clients.AnyAsync(c => c.Balance == marker);
    }

    [BenchmarkCategory(SingleCategory)]
    [Benchmark(Baseline = true, Description = "ADO.NET (hand-written)")]
    public async Task<Client?> SingleAdoNet()
    {
        await using var connection = await OpenAsync();
        await using var cmd = Command(connection, SingleSql);
        await using var reader = await cmd.ExecuteReaderAsync();
        return await reader.ReadAsync() ? ReadClient(reader) : null;
    }

    [BenchmarkCategory(SingleCategory)]
    [Benchmark(Description = "cl2j.Database (QuerySingle, filter)")]
    public async Task<Client?> SingleCl2j()
    {
        await using var connection = await OpenAsync();
        return await Sessions.Use(connection).Table<Client>().QuerySingle(new { Balance = Marker });
    }

    [BenchmarkCategory(SingleCategory)]
    [Benchmark(Description = "Dapper")]
    public async Task<Client?> SingleDapper()
    {
        await using var connection = await OpenAsync();
        return await connection.QueryFirstOrDefaultAsync<Client>(SingleSql, new { Balance = Marker });
    }

    [BenchmarkCategory(SingleCategory)]
    [Benchmark(Description = "EF Core 10 (FirstOrDefaultAsync, AsNoTracking)")]
    public async Task<Client?> SingleEf()
    {
        var marker = Marker;
        await using var context = new BenchContext(EfOptions);
        return await context.Clients.AsNoTracking().FirstOrDefaultAsync(c => c.Balance == marker);
    }

    private static SqlCommand Command(SqlConnection connection, string sql)
    {
        var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.Add(new SqlParameter("@Balance", SqlDbType.Decimal) { Precision = 12, Scale = 2, Value = Marker });
        return cmd;
    }
}
#endif
