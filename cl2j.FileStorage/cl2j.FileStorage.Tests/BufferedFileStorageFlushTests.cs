using cl2j.FileStorage.Extensions;
using Xunit;

namespace cl2j.FileStorage.Tests
{
    /// <summary>
    ///     What a flush of <see cref="BufferedFileStorage"/> writes: nothing when nothing is
    ///     buffered, and every appended line exactly once, including one appended while a write is
    ///     still in progress.
    ///
    ///     <para>
    ///     The interval is one hour, so the timer never ticks here: every flush is the test's own.
    ///     </para>
    /// </summary>
    public sealed class BufferedFileStorageFlushTests
    {
        private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);
        private const string Pattern = "log_{0:yyyyMMdd}_{1:00}.log";

        /// <summary>Counts the appends, and holds the first one until the test releases it.</summary>
        private sealed class GatedProvider : InMemoryFileStorageProvider
        {
            private readonly TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);
            private int appends;

            public int Appends => Volatile.Read(ref appends);

            public Task Entered => entered.Task;

            public void Release() => released.TrySetResult();

            public override async Task AppendAsync(string name, Stream stream)
            {
                if (Interlocked.Increment(ref appends) == 1)
                {
                    entered.TrySetResult();
                    await released.Task;
                }

                await base.AppendAsync(name, stream);
            }
        }

        private static BufferedFileStorage Storage(GatedProvider provider) =>
            new(provider, Pattern, 1024 * 1024, TimeSpan.FromHours(1), clearFile: false);

        [Fact]
        public async Task A_flush_with_nothing_buffered_writes_nothing()
        {
            var provider = new GatedProvider();
            provider.Release();
            var storage = Storage(provider);

            await storage.FlushAsync();
            storage.Dispose();

            Assert.Equal(0, provider.Appends);
            Assert.Empty(provider.Files);
        }

        [Fact]
        public async Task A_flush_that_waited_behind_one_that_took_everything_writes_nothing()
        {
            var provider = new GatedProvider();
            using var storage = Storage(provider);
            await storage.AppendAsync("only line");

            var first = storage.FlushAsync();
            await provider.Entered.WaitAsync(Deadline, TestContext.Current.CancellationToken);

            // The first flush has taken the buffer and is held inside the write, so this one waits.
            var second = storage.FlushAsync();
            Assert.False(second.IsCompleted);

            provider.Release();
            await Task.WhenAll(first, second).WaitAsync(Deadline, TestContext.Current.CancellationToken);

            Assert.Equal(1, provider.Appends);
            Assert.Equal("only line", provider.Text(storage.CurrentFileName));
        }

        [Fact]
        public async Task A_line_appended_while_a_write_is_in_progress_is_written_once_by_the_next_flush()
        {
            var provider = new GatedProvider();
            using var storage = Storage(provider);
            await storage.AppendAsync("first|");

            var first = storage.FlushAsync();
            await provider.Entered.WaitAsync(Deadline, TestContext.Current.CancellationToken);

            await storage.AppendAsync("second|").WaitAsync(Deadline, TestContext.Current.CancellationToken);
            var second = storage.FlushAsync();

            provider.Release();
            await Task.WhenAll(first, second).WaitAsync(Deadline, TestContext.Current.CancellationToken);

            Assert.Equal(2, provider.Appends);
            Assert.Equal("first|second|", provider.Text(storage.CurrentFileName));
        }
    }
}
