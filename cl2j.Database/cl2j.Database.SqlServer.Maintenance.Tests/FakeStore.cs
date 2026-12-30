using Microsoft.Extensions.Logging;

namespace cl2j.Database.SqlServer.Maintenance.Tests
{
    //A database that answers what a test says, and records what it is asked.
    internal sealed class FakeStore : IMaintenanceStore
    {
        public List<string> Calls { get; } = [];
        public Rights Rights { get; set; } = new([], 3, true, true, 5, false);
        public List<StatisticFacts> Statistics { get; } = [];
        public List<IndexSize> Indexes { get; } = [];
        public bool Locked { get; set; }

        //What each step does, beyond recording it.
        public Func<CancellationToken, Task> OnRights { get; set; } = _ => Task.CompletedTask;
        public Func<CancellationToken, Task> OnList { get; set; } = _ => Task.CompletedTask;
        public Func<IndexSize, CancellationToken, Task<IndexFacts?>> OnMeasure { get; set; } = (i, _) => Task.FromResult<IndexFacts?>(HalfEmpty(i));
        public Func<string, CancellationToken, Task> OnAction { get; set; } = (_, _) => Task.CompletedTask;
        public List<(string Name, int FillFactor, bool Online, TimeSpan LockWait)> Rebuilds { get; } = [];
        public List<(string Name, bool FullScan)> Updates { get; } = [];

        public static IndexFacts HalfEmpty(IndexSize index) => new(index, 40, 100);

        public async Task<IAsyncDisposable?> TryLock(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls.Add("lock");
            await Task.Yield();
            return Locked ? null : new Release(this);
        }

        public async Task<Rights> GetRights(CancellationToken cancellationToken)
        {
            Calls.Add("rights");
            await OnRights(cancellationToken);
            return Rights;
        }

        public async Task<IReadOnlyList<StatisticFacts>> GetStatistics(CancellationToken cancellationToken)
        {
            Calls.Add("statistics");
            await OnList(cancellationToken);
            return Statistics;
        }

        public async Task<IReadOnlyList<IndexSize>> GetIndexes(long minPages, CancellationToken cancellationToken)
        {
            Calls.Add($"indexes {minPages}");
            await OnList(cancellationToken);
            return Indexes;
        }

        public Task<IndexFacts?> Measure(IndexSize index, CancellationToken cancellationToken)
        {
            Calls.Add($"measure {index.Name}");
            return OnMeasure(index, cancellationToken);
        }

        public Task UpdateStatistic(StatisticFacts statistic, bool fullScan, CancellationToken cancellationToken)
        {
            Calls.Add($"update {statistic.Name}");
            Updates.Add((statistic.Name, fullScan));
            return OnAction(statistic.Name, cancellationToken);
        }

        public Task RebuildIndex(IndexSize index, int fillFactor, bool online, TimeSpan lockWait, CancellationToken cancellationToken)
        {
            Calls.Add($"rebuild {index.Name}");
            Rebuilds.Add((index.Name, fillFactor, online, lockWait));
            return OnAction(index.Name, cancellationToken);
        }

        private sealed class Release(FakeStore store) : IAsyncDisposable
        {
            public ValueTask DisposeAsync()
            {
                store.Calls.Add("release");
                return ValueTask.CompletedTask;
            }
        }
    }

    internal sealed class ListLogger : ILogger
    {
        public List<(LogLevel Level, string Message, Exception? Error)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception), exception));
    }
}
