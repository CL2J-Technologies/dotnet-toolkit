using System.Diagnostics;
using System.Globalization;
using cl2j.Database;
using cl2j.Database.ColdStart;
#if !CL2J_PACKAGE
using cl2j.Database.Databases;
using cl2j.Database.SqlServer;
using Microsoft.Extensions.Logging.Abstractions;
#endif
using Microsoft.Data.SqlClient;

// Cold start of cl2j.Database: how long the first Query<T> takes in a fresh process, which is
// where a reader used to be compiled at run time and is now generated at build time.
// BenchmarkDotNet measures steady state after warm-up, so it cannot see this; hence a program of
// its own that starts itself over and over.
//
//   dotnet run -c Release --project benchmarks/cl2j.Database.ColdStart -- [--runs 7] [--fallback]
//
// The driver (no --child) starts one discarded process, to warm the operating system's file
// cache, then --runs measured ones, and prints the median and the range of the first call and the
// median of the second. --fallback forces the run-time reader instead of the generated one.

const string ConnectionStringVariable = "CL2J_BENCH_SQL";

// A computed row: no table to create, the same shape on every server.
const string Sql = """
    SELECT TOP 100 CAST(ROW_NUMBER() OVER (ORDER BY object_id) AS int) AS Id,
           CAST(name AS nvarchar(50)) AS Name, CAST(1.5 AS decimal(12,2)) AS Balance, CAST(1 AS bit) AS Active,
           SYSDATETIMEOFFSET() AS CreatedOn, CAST(N'x@y.z' AS nvarchar(50)) AS Email
    FROM sys.all_objects
    """;

var connectionString = Environment.GetEnvironmentVariable(ConnectionStringVariable);
if (string.IsNullOrWhiteSpace(connectionString))
{
    await Console.Error.WriteLineAsync($"The environment variable {ConnectionStringVariable} is not set. See benchmarks/README.md.");
    return 1;
}

var fallback = args.Contains("--fallback");
return args.Contains("--child")
    ? await RunChild(connectionString, fallback)
    : await RunDriver(args, fallback);

static async Task<int> RunChild(string connectionString, bool fallback)
{
    // The switch means nothing to a version before 6.7.0, which has no generated readers.
    if (fallback)
        AppContext.SetSwitch("cl2j.Database.DisableGeneratedReaders", true);

#if CL2J_PACKAGE
#pragma warning disable CS0618 // Bare connections resolve their builder from the static registry, before 7.0.
    cl2j.Database.SqlServer.SqlServer.Register();
#pragma warning restore CS0618
#else
    var database = new SqlServerDatabase(connectionString, new DatabaseOptions(), NullLogger.Instance, new SqlServerCommandBuilder());
#endif

    await using var connection = new SqlConnection(Environment.GetEnvironmentVariable(ConnectionStringVariable));
    await connection.OpenAsync();

    // The connection and the server are warm before the clock starts: only cl2j's first call is timed.
    await using (var ping = new SqlCommand("SELECT 1", connection))
        await ping.ExecuteScalarAsync();

    var clock = Stopwatch.StartNew();
#if CL2J_PACKAGE
    var rows = (await connection.Query<Row>(Sql)).Count;
#else
    var rows = (await database.Use(connection).Query<Row>(Sql)).Count;
#endif
    var first = clock.Elapsed.TotalMilliseconds;

    clock.Restart();
#if CL2J_PACKAGE
    await connection.Query<Row>(Sql);
#else
    await database.Use(connection).Query<Row>(Sql);
#endif
    var second = clock.Elapsed.TotalMilliseconds;

    Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{first} {second} {rows}"));
    return 0;
}

static async Task<int> RunDriver(string[] args, bool fallback)
{
    var runs = 7;
    var at = Array.IndexOf(args, "--runs");
    if (at >= 0 && (at + 1 >= args.Length || !int.TryParse(args[at + 1], CultureInfo.InvariantCulture, out runs) || runs < 1))
    {
        await Console.Error.WriteLineAsync("--runs takes a positive number.");
        return 1;
    }

    await RunOnce(fallback); // discarded: the first start of the program pays for the file cache

    List<double> first = [];
    List<double> second = [];
    for (var i = 0; i < runs; ++i)
    {
        var (f, s) = await RunOnce(fallback);
        first.Add(f);
        second.Add(s);
    }

    first.Sort();
    second.Sort();
    Console.WriteLine($"| {(fallback ? "run-time reader" : "default")} | {Format(Median(first))} | {Format(first[0])} to {Format(first[^1])} | {Format(Median(second))} | {runs} |");
    return 0;
}

static async Task<(double First, double Second)> RunOnce(bool fallback)
{
    // `dotnet run` starts this program through the dotnet host, which then needs the assembly's path.
    var host = Environment.ProcessPath!;
    var start = new ProcessStartInfo(host) { RedirectStandardOutput = true };
    if (string.Equals(Path.GetFileNameWithoutExtension(host), "dotnet", StringComparison.OrdinalIgnoreCase))
        start.ArgumentList.Add(typeof(Row).Assembly.Location);
    start.ArgumentList.Add("--child");
    if (fallback)
        start.ArgumentList.Add("--fallback");

    using var process = Process.Start(start) ?? throw new InvalidOperationException("The measuring process did not start.");
    var output = await process.StandardOutput.ReadToEndAsync();
    await process.WaitForExitAsync();
    if (process.ExitCode != 0)
        throw new InvalidOperationException($"The measuring process failed with exit code {process.ExitCode}.");

    // The result is the last line: before 6.7.0 the library writes its own diagnostics to the console first.
    var lastLine = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[^1];
    var parts = lastLine.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    return (double.Parse(parts[0], CultureInfo.InvariantCulture), double.Parse(parts[1], CultureInfo.InvariantCulture));
}

static double Median(List<double> sorted)
{
    var middle = sorted.Count / 2;
    return sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
}

static string Format(double ms) => ms.ToString("F1", CultureInfo.InvariantCulture);
