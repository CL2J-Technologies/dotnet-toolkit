using cl2j.FileStorage.Core;
using cl2j.FileStorage.Extensions;
using Xunit;

namespace cl2j.FileStorage.Tests
{
    [CollectionDefinition(Name, DisableParallelization = true)]
    public sealed class ConsoleOutputDefinition
    {
        /// <summary>Tests that swap <see cref="Console.Out"/> run alone: it is shared by the whole process.</summary>
        public const string Name = "Console output";
    }

    /// <summary>
    ///     The timer tick of <see cref="BufferedFileStorage"/> is an <c>async void</c> method, where
    ///     anything that escapes terminates the process. It has two catches: one for a tick that
    ///     finds the instance disposed, silent, and one for every other failure, which is reported
    ///     on the console. Neither can be reached by a provider whose <em>write</em> throws: the
    ///     flush retries the write and reports it from inside, so the tick never sees it. What
    ///     reaches the tick is a failure <em>before</em> the write — here, the provider failing to
    ///     size the file it is about to name.
    ///
    ///     <para>
    ///     The tick is called directly, not through the timer, and its completion is awaited through
    ///     the <see cref="SynchronizationContext"/> that every <c>async void</c> method notifies
    ///     when it finishes: no sleep, no timer, no race.
    ///     </para>
    /// </summary>
    [Collection(ConsoleOutputDefinition.Name)]
    public sealed class BufferedFileStorageTickFaultTests
    {
        private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);
        private const string Pattern = "log_{0:yyyyMMdd}_{1:00}.log";

        /// <summary>A provider that cannot size a file while <see cref="Fault"/> is set.</summary>
        private sealed class SizingFailsProvider : InMemoryFileStorageProvider
        {
            public Exception? Fault { get; set; }

            public override Task<FileStoreFileInfo?> GetInfoAsync(string name) =>
                Fault is null ? base.GetInfoAsync(name) : Task.FromException<FileStoreFileInfo?>(Fault);
        }

        /// <summary>Tells when an <c>async void</c> method started under it has finished, and what escaped from it.</summary>
        private sealed class AsyncVoidWatcher : SynchronizationContext
        {
            private readonly TaskCompletionSource completed = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public List<Exception> Escaped { get; } = [];

            public Task Completed => completed.Task;

            // Continuations run where they are posted, and an exception rethrown on this context —
            // which is how an async void method surfaces one — is recorded instead of thrown.
            public override void Post(SendOrPostCallback d, object? state)
            {
                try
                {
                    d(state);
                }
                catch (Exception e)
                {
                    Escaped.Add(e);
                }
            }

            public override void OperationCompleted() => completed.TrySetResult();
        }

        private static AsyncVoidWatcher Tick(BufferedFileStorage storage)
        {
            var watcher = new AsyncVoidWatcher();
            var previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(watcher);
            try
            {
                storage.RefreshAsync(null);
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
            }

            return watcher;
        }

        private sealed class CapturedConsole : IDisposable
        {
            private readonly TextWriter previous = Console.Out;
            private readonly StringWriter captured = new();

            public CapturedConsole() => Console.SetOut(captured);

            public string Text => captured.ToString();

            public void Dispose() => Console.SetOut(previous);
        }

        [Fact]
        public async Task A_tick_that_fails_with_ObjectDisposedException_is_swallowed_and_loses_nothing()
        {
            var provider = new SizingFailsProvider { Fault = new ObjectDisposedException("provider") };
            var storage = new BufferedFileStorage(provider, Pattern, 1024 * 1024, TimeSpan.FromHours(1), clearFile: false);
            await storage.AppendAsync("kept line");

            using var console = new CapturedConsole();
            var tick = Tick(storage);
            await tick.Completed.WaitAsync(Deadline, TestContext.Current.CancellationToken);

            Assert.Empty(tick.Escaped);
            Assert.Equal(string.Empty, console.Text);
            Assert.Empty(provider.Files);

            // The buffer was not taken, so the next flush still has the line.
            provider.Fault = null;
            storage.Dispose();
            Assert.Equal("kept line", provider.Text(storage.CurrentFileName));
        }

        [Fact]
        public async Task A_tick_that_fails_for_any_other_reason_reports_it_on_the_console_and_loses_nothing()
        {
            var provider = new SizingFailsProvider { Fault = new IOException("the disk is gone") };
            var storage = new BufferedFileStorage(provider, Pattern, 1024 * 1024, TimeSpan.FromHours(1), clearFile: false);
            await storage.AppendAsync("kept line");

            using var console = new CapturedConsole();
            var tick = Tick(storage);
            await tick.Completed.WaitAsync(Deadline, TestContext.Current.CancellationToken);

            Assert.Empty(tick.Escaped);
            Assert.Contains("BufferedFileStorage: Exception occured flushing to file", console.Text);
            Assert.Contains("the disk is gone", console.Text);
            Assert.Empty(provider.Files);

            provider.Fault = null;
            storage.Dispose();
            Assert.Equal("kept line", provider.Text(storage.CurrentFileName));
        }
    }
}
