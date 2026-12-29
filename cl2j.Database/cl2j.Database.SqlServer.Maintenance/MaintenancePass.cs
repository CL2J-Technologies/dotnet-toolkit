using Microsoft.Extensions.Logging;

namespace cl2j.Database.SqlServer.Maintenance
{
    //One pass: its deadline, what it has done, and the line each operation writes.
    internal sealed class MaintenancePass : IDisposable
    {
        private readonly TimeProvider timeProvider;
        private readonly ILogger logger;
        private readonly CancellationToken caller;
        private readonly CancellationTokenSource deadline;
        private readonly CancellationTokenSource linked;
        private readonly List<MaintenanceOperation> operations = [];
        private readonly long started;
        private bool cutShort;

        public MaintenancePass(TimeSpan budget, TimeProvider timeProvider, ILogger logger, CancellationToken caller)
        {
            this.timeProvider = timeProvider;
            this.logger = logger;
            this.caller = caller;
            started = timeProvider.GetTimestamp();
            deadline = new CancellationTokenSource(budget, timeProvider);
            linked = CancellationTokenSource.CreateLinkedTokenSource(caller, deadline.Token);
        }

        //Cancelled by the caller, or at the end of the budget.
        public CancellationToken Token => linked.Token;

        public TimeSpan Elapsed => timeProvider.GetElapsedTime(started);

        public bool IsOver => deadline.IsCancellationRequested;

        public int Examined { get; set; }

        //Something waits for the next pass.
        public void LeaveSome() => cutShort = true;

        //Runs what is due, unless the budget is spent. A statement cut at the deadline has not failed.
        public async Task Run(MaintenanceOperation operation, Func<CancellationToken, Task> action)
        {
            caller.ThrowIfCancellationRequested();
            if (IsOver)
            {
                Add(operation with { Outcome = MaintenanceOutcome.LeftForNextPass });
                return;
            }

            var from = timeProvider.GetTimestamp();
            try
            {
                await action(Token);
                Add(operation with { Outcome = MaintenanceOutcome.Done, Duration = timeProvider.GetElapsedTime(from) });
            }
            catch (Exception exception) when (!caller.IsCancellationRequested)
            {
                var duration = timeProvider.GetElapsedTime(from);
                Add(IsOver
                    ? operation with { Outcome = MaintenanceOutcome.LeftForNextPass, Duration = duration }
                    : operation with { Outcome = MaintenanceOutcome.Failed, Duration = duration, Error = exception });
            }
        }

        public void Add(MaintenanceOperation operation)
        {
            operations.Add(operation);
            if (operation.Outcome == MaintenanceOutcome.LeftForNextPass)
                LeaveSome();

            var level = operation.Outcome switch
            {
                MaintenanceOutcome.Done or MaintenanceOutcome.WouldDo => LogLevel.Information,
                MaintenanceOutcome.Failed => LogLevel.Error,
                _ => LogLevel.Warning
            };
            if (!logger.IsEnabled(level))
                return;

            var name = operation.Name is null ? "" : $".[{operation.Name}]";
            logger.Log(level, operation.Error, "Maintenance of {Target} {Object}: {Outcome} ({SizeMB:F1} MB, measure {Measure:F1}, {Duration}).",
                operation.Target, $"[{operation.Schema}].[{operation.Table}]{name}", operation.Outcome, operation.SizeMB, operation.Measure, operation.Duration);
        }

        public MaintenanceReport Report() => Report(cutShort ? MaintenancePassStatus.TimeBudgetReached : MaintenancePassStatus.Completed);

        public MaintenanceReport Report(MaintenancePassStatus status) => new(status, operations, Examined, Elapsed);

        public void Dispose()
        {
            linked.Dispose();
            deadline.Dispose();
        }
    }
}
