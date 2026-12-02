using cl2j.FileStorage.Provider.Disk;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace cl2j.FileStorage.Disk.Tests
{
    /// <summary>
    ///     What <c>WriteAsync</c> does when the rename that publishes the written file fails. On a
    ///     real file system that takes another process holding the target, and only on Windows, so
    ///     these tests replace the file calls and record the waits instead of sleeping through them.
    /// </summary>
    public sealed class FileStorageProviderDiskReplaceFaultTests : IDisposable
    {
        private readonly string root;

        public FileStorageProviderDiskReplaceFaultTests()
        {
            root = Path.Combine(Path.GetTempPath(), "cl2j-filestorage-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
        }

        public void Dispose() => Directory.Delete(root, recursive: true);

        /// <summary>The real calls, preceded by the failure the test asked for.</summary>
        private sealed class FaultyFileOperations : DiskFileOperations
        {
            /// <summary>How many calls to <c>Replace</c> fail before one goes through.</summary>
            public int ReplaceFailures { get; set; }

            public Exception ReplaceFault { get; set; } = new IOException("the target is held open");

            public Exception? MoveFault { get; set; }

            public Exception? DeleteFault { get; set; }

            public List<string> Calls { get; } = [];

            public override void Replace(string sourceFileName, string destinationFileName)
            {
                Calls.Add("Replace");
                if (ReplaceFailures > 0)
                {
                    --ReplaceFailures;
                    throw ReplaceFault;
                }

                base.Replace(sourceFileName, destinationFileName);
            }

            public override void Move(string sourceFileName, string destinationFileName)
            {
                Calls.Add("Move");
                if (MoveFault is not null)
                    throw MoveFault;

                base.Move(sourceFileName, destinationFileName);
            }

            public override void Delete(string fileName)
            {
                Calls.Add("Delete");
                if (DeleteFault is not null)
                    throw DeleteFault;

                base.Delete(fileName);
            }

            public override void Wait(int milliseconds) => Calls.Add($"Wait {milliseconds}");
        }

        private FileStorageProviderDisk Provider(DiskFileOperations operations)
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Disk:Path"] = root })
                .Build();

            var provider = new FileStorageProviderDisk { FileOperations = operations };
            provider.Initialize("Disk", configuration.GetSection("Disk"));
            return provider;
        }

        private string Target => Path.Combine(root, "file.txt");

        private async Task WriteOverAnExistingFileAsync(FileStorageProviderDisk provider)
        {
            await File.WriteAllTextAsync(Target, "old", TestContext.Current.CancellationToken);
            using var content = new MemoryStream("new"u8.ToArray());
            await provider.WriteAsync("file.txt", content, null);
        }

        private Task<string> TargetContentAsync() => File.ReadAllTextAsync(Target, TestContext.Current.CancellationToken);

        private string[] Temporaries() => Directory.GetFiles(root, "*.tmp");

        [Fact]
        public void The_real_wait_of_no_duration_returns()
        {
            //The only member no other test runs outside Windows: the tests below record the waits
            //instead of sleeping through them.
            new DiskFileOperations().Wait(0);
        }

        [Fact]
        public async Task A_replacement_that_fails_twice_is_tried_again_after_a_growing_wait()
        {
            var operations = new FaultyFileOperations { ReplaceFailures = 2 };

            await WriteOverAnExistingFileAsync(Provider(operations));

            Assert.Equal(["Replace", "Wait 50", "Replace", "Wait 100", "Replace"], operations.Calls);
            Assert.Equal("new", await TargetContentAsync());
            Assert.Empty(Temporaries());
        }

        [Fact]
        public async Task After_five_failed_replacements_the_file_is_moved_over_the_target()
        {
            var operations = new FaultyFileOperations { ReplaceFailures = int.MaxValue };

            await WriteOverAnExistingFileAsync(Provider(operations));

            Assert.Equal(
                ["Replace", "Wait 50", "Replace", "Wait 100", "Replace", "Wait 150", "Replace", "Wait 200", "Replace", "Move"],
                operations.Calls);
            Assert.Equal("new", await TargetContentAsync());
            Assert.Empty(Temporaries());
        }

        [Fact]
        public async Task When_the_last_move_fails_too_the_caller_gets_its_error_and_the_old_file_stays()
        {
            var moveFault = new IOException("still held");
            var operations = new FaultyFileOperations { ReplaceFailures = int.MaxValue, MoveFault = moveFault };

            var thrown = await Assert.ThrowsAsync<IOException>(() => WriteOverAnExistingFileAsync(Provider(operations)));

            Assert.Same(moveFault, thrown);
            Assert.Equal("Delete", operations.Calls[^1]);
            Assert.Equal("old", await TargetContentAsync());
            Assert.Empty(Temporaries());
        }

        [Fact]
        public async Task A_replacement_refused_for_another_reason_than_IO_is_not_tried_again()
        {
            var refusal = new UnauthorizedAccessException("read only");
            var operations = new FaultyFileOperations { ReplaceFailures = 1, ReplaceFault = refusal };

            var thrown = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => WriteOverAnExistingFileAsync(Provider(operations)));

            Assert.Same(refusal, thrown);
            Assert.Equal(["Replace", "Delete"], operations.Calls);
            Assert.Equal("old", await TargetContentAsync());
            Assert.Empty(Temporaries());
        }

        [Fact]
        public async Task A_cleanup_that_fails_does_not_hide_the_error_of_the_write()
        {
            var refusal = new UnauthorizedAccessException("read only");
            var operations = new FaultyFileOperations
            {
                ReplaceFailures = 1,
                ReplaceFault = refusal,
                DeleteFault = new IOException("the temporary is held too"),
            };

            var thrown = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => WriteOverAnExistingFileAsync(Provider(operations)));

            Assert.Same(refusal, thrown);
            Assert.Equal("old", await TargetContentAsync());
            Assert.Single(Temporaries());
        }
    }
}
