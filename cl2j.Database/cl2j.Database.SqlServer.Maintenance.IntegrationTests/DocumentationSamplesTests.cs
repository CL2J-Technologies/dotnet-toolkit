using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace cl2j.Database.SqlServer.Maintenance.IntegrationTests.DocumentationSamples
{
    //The samples of docs/providers/sqlserver-maintenance.md and of the README of the package. A
    //sample changed in a page is changed here, and the other way round.

    //sample: MaintenanceTimer1
    public class NightlyMaintenance(ISqlServerMaintenance maintenance, ILogger<NightlyMaintenance> logger)
    {
        //Six fields, the first being the seconds. The times are UTC.
        [Function("UpdateStatistics")]
        public async Task Statistics([TimerTrigger("0 0 6 * * *")] TimerInfo timer, CancellationToken cancellationToken)
        {
            if (!Missed(timer))
                logger.LogReport(await maintenance.UpdateStatistics(cancellationToken));
        }

        [Function("RebuildIndexes")]
        public async Task Indexes([TimerTrigger("0 30 6 * * *")] TimerInfo timer, CancellationToken cancellationToken)
        {
            if (!Missed(timer))
                logger.LogReport(await maintenance.RebuildIndexes(cancellationToken));
        }

        //A run made late, the application having been stopped at its hour, would work in the day.
        private bool Missed(TimerInfo timer)
        {
            if (timer.IsPastDue)
                logger.LogWarning("A maintenance run was missed: nothing is done until the next one.");
            return timer.IsPastDue;
        }
    }
    //end sample

    //sample: MaintenanceReport1
    public static class MaintenanceLog
    {
        public static void LogReport(this ILogger logger, MaintenanceReport report)
        {
            if (!logger.IsEnabled(LogLevel.Information))
                return;

            logger.LogInformation("Maintenance {Status}: {Examined} examined, {Acted} reported, {Duration}.",
                report.Status, report.Examined, report.Operations.Count, report.Duration);

            foreach (var operation in report.Operations)
            {
                logger.LogInformation("{Outcome} {Schema}.{Table} {Name}: {SizeMB:F0} MB, measure {Measure:F1}, {Duration}",
                    operation.Outcome, operation.Schema, operation.Table, operation.Name, operation.SizeMB, operation.Measure, operation.Duration);
            }
        }
    }
    //end sample

    //sample: MaintenanceService1
    public class MaintenanceService(ISqlServerMaintenance maintenance, ILogger<MaintenanceService> logger) : BackgroundService
    {
        private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("America/Toronto");
        private static readonly TimeOnly At = new(2, 0);

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                //The first run waits for the night too: a deployment in the day starts no maintenance.
                await Task.Delay(UntilNext(DateTimeOffset.UtcNow), stoppingToken);
                try
                {
                    logger.LogReport(await maintenance.UpdateStatistics(stoppingToken));
                    logger.LogReport(await maintenance.RebuildIndexes(stoppingToken));
                }
                catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(exception, "The maintenance of the night failed.");
                }
            }
        }

        public static TimeSpan UntilNext(DateTimeOffset now)
        {
            var local = TimeZoneInfo.ConvertTime(now, Zone).DateTime;
            var next = DateOnly.FromDateTime(local).ToDateTime(At);
            //A minute of margin: a timer that fires a little early must not run the night twice.
            if (next <= local.AddMinutes(1))
                next = next.AddDays(1);
            //The night the clocks jump forward has no 2:00.
            while (Zone.IsInvalidTime(next))
                next = next.AddHours(1);
            return TimeZoneInfo.ConvertTimeToUtc(next, Zone) - now.UtcDateTime;
        }
    }
    //end sample

    public static class Samples
    {
        public static void Registration(IServiceCollection services, string maintenanceConnectionString, string reportingConnectionString)
        {
            //sample: MaintenanceRegistration1
            services.AddSqlServerMaintenance(o => o.ConnectionString = maintenanceConnectionString);
            services.AddSqlServerMaintenance("reporting", o => o.ConnectionString = reportingConnectionString);   // one more database
            //end sample
        }

        public static void Background(IServiceCollection services, string maintenanceConnectionString)
        {
            //sample: MaintenanceService2
            services.AddSqlServerMaintenance(o => o.ConnectionString = maintenanceConnectionString);
            services.AddHostedService<MaintenanceService>();
            //end sample
        }

        public static void DryRun(IServiceCollection services, string maintenanceConnectionString)
        {
            //sample: MaintenanceDryRun1
            services.AddSqlServerMaintenance(o =>
            {
                o.ConnectionString = maintenanceConnectionString;
                o.DryRun = true;   // measures and reports, changes nothing
            });
            //end sample
        }

        public static void Readme(IServiceCollection services, string maintenanceConnectionString)
        {
            //sample: ReadmeMaintenance1
            services.AddSqlServerMaintenance(o => o.ConnectionString = maintenanceConnectionString);
            //end sample
        }

        public static async Task Call(ISqlServerMaintenance maintenance, CancellationToken cancellationToken)
        {
            //sample: ReadmeMaintenance2
            var statistics = await maintenance.UpdateStatistics(cancellationToken);
            var indexes = await maintenance.RebuildIndexes(cancellationToken);
            //end sample
            _ = (statistics, indexes);
        }
    }

    [Collection(ServerCollection.Name)]
    public class MaintenanceSampleTests(ServerFixture server)
    {
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        //2:00 in Toronto is 7:00 UTC in winter and 6:00 in summer. The clocks jump from 2:00 to 3:00
        //on 8 March 2026, and go back on 1 November 2026.
        [Theory]
        [InlineData("2026-01-10T12:00:00Z", "2026-01-11T07:00:00Z")]
        [InlineData("2026-01-10T06:00:00Z", "2026-01-10T07:00:00Z")]
        [InlineData("2026-01-10T06:59:59Z", "2026-01-11T07:00:00Z")]
        [InlineData("2026-03-08T05:00:00Z", "2026-03-08T07:00:00Z")]
        [InlineData("2026-11-01T07:00:00Z", "2026-11-02T07:00:00Z")]
        public void The_service_waits_for_the_next_night(string now, string next)
        {
            var at = DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture);

            var wait = MaintenanceService.UntilNext(at);

            Assert.Equal(DateTimeOffset.Parse(next, System.Globalization.CultureInfo.InvariantCulture), at + wait);
        }

        [Fact]
        public async Task The_timer_function_runs_both_operations()
        {
            var database = await server.CreateDatabase();
            var services = new ServiceCollection();
            Samples.Registration(services, database.ConnectionString, database.ConnectionString);
            await using var provider = services.BuildServiceProvider();
            var log = new RecordingLogger<NightlyMaintenance>();
            var functions = new NightlyMaintenance(provider.GetRequiredService<ISqlServerMaintenance>(), log);

            await functions.Statistics(new TimerInfo(), Token);
            await functions.Indexes(new TimerInfo(), Token);

            Assert.Equal([LogLevel.Information, LogLevel.Information], log.Levels);
        }

        [Fact]
        public async Task The_timer_function_leaves_a_missed_run_to_the_next_one()
        {
            var services = new ServiceCollection();
            //A database that cannot be reached: a pass that started would throw.
            const string nowhere = "Server=127.0.0.1,1;Database=none;User Id=none;Password=none;Connect Timeout=1";
            Samples.Registration(services, nowhere, nowhere);
            await using var provider = services.BuildServiceProvider();
            var log = new RecordingLogger<NightlyMaintenance>();
            var functions = new NightlyMaintenance(provider.GetRequiredService<ISqlServerMaintenance>(), log);

            await functions.Statistics(new TimerInfo { IsPastDue = true }, Token);
            await functions.Indexes(new TimerInfo { IsPastDue = true }, Token);

            Assert.Equal([LogLevel.Warning, LogLevel.Warning], log.Levels);
        }

        private sealed class RecordingLogger<T> : ILogger<T>
        {
            public List<LogLevel> Levels { get; } = [];

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => NullLogger.Instance.BeginScope(state);

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Levels.Add(logLevel);
        }
    }
}
