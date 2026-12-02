using System.Reflection;
using Xunit;

namespace cl2j.Scripting.Tests
{
    /// <summary>
    ///     An assembly <see cref="ScriptOptions"/> cannot add is reported to
    ///     <see cref="ScriptOptions.AssemblyLoadFailed"/> and left out, never thrown.
    /// </summary>
    public class ScriptOptionsLoadFailureTests
    {
        private const string Missing = "cl2j.NoSuchAssembly, Version=1.0.0.0";

        /// <summary>An assembly with no file of its own, which references one that does not exist.</summary>
        private sealed class ReferencesAMissingAssembly : Assembly
        {
            public override string Location => string.Empty;

            public override string? FullName => "ReferencesAMissingAssembly";

            public override AssemblyName[] GetReferencedAssemblies() => [new AssemblyName(Missing)];
        }

        /// <summary>An assembly that fails as soon as it is asked where it is.</summary>
        private sealed class CannotSayWhereItIs : Assembly
        {
            public override string Location => throw new NotSupportedException("no location");

            public override string? FullName => "CannotSayWhereItIs";
        }

        /// <summary>An assembly that claims a file which is not there.</summary>
        private sealed class ClaimsAMissingFile : Assembly
        {
            public override string Location => Path.Combine(Path.GetTempPath(), "cl2j-no-such-assembly", "gone.dll");

            public override string? FullName => "ClaimsAMissingFile";
        }

        private static (ScriptOptions Options, List<(string Message, Exception Error)> Reports) Recording()
        {
            var reports = new List<(string, Exception)>();
            var options = new ScriptOptions { AssemblyLoadFailed = (message, error) => reports.Add((message, error)) };
            return (options, reports);
        }

        [Fact]
        public void A_reference_that_cannot_be_built_is_reported_with_the_assembly_and_the_error()
        {
            var (options, reports) = Recording();

            Assert.False(options.AddAssembly(new ClaimsAMissingFile()));

            var report = Assert.Single(reports);
            Assert.Equal("Failed to load assembly ClaimsAMissingFile", report.Message);
            Assert.IsAssignableFrom<IOException>(report.Error);
        }

        [Fact]
        public void A_referenced_assembly_that_cannot_be_loaded_is_reported_and_the_others_are_still_added()
        {
            var (options, reports) = Recording();

            options.AddAssemblies([new ReferencesAMissingAssembly(), typeof(ScriptOptionsLoadFailureTests).Assembly], recursive: false);
            Assert.Empty(reports);

            options.AddAssemblies([new ReferencesAMissingAssembly(), typeof(object).Assembly], recursive: true);

            var report = Assert.Single(reports);
            Assert.Equal("Failed to load referenced assemblies for ReferencesAMissingAssembly", report.Message);
            Assert.IsType<FileNotFoundException>(report.Error);
            Assert.Equal(2, options.Assemblies.Count);
        }

        [Fact]
        public void An_assembly_that_throws_is_reported_and_the_next_one_is_still_added()
        {
            var (options, reports) = Recording();

            options.AddAssemblies([new CannotSayWhereItIs(), typeof(ScriptOptionsLoadFailureTests).Assembly]);

            var report = Assert.Single(reports);
            Assert.Equal("Failed to load assembly CannotSayWhereItIs", report.Message);
            Assert.Equal("no location", report.Error.Message);
            Assert.Single(options.Assemblies);
        }

        [Fact]
        public void With_no_action_a_failure_is_ignored()
        {
            var options = new ScriptOptions { AssemblyLoadFailed = null };

            Assert.False(options.AddAssembly(new ClaimsAMissingFile()));
            options.AddAssemblies([new CannotSayWhereItIs(), new ReferencesAMissingAssembly()], recursive: true);

            Assert.Empty(options.Assemblies);
        }

        /// <summary>Runs alone: <see cref="Console.Out"/> is shared by the whole process.</summary>
        [Collection(ConsoleOutputDefinition.Name)]
        public class OnTheConsole
        {
            [Fact]
            public void Unless_told_otherwise_a_failure_is_written_to_the_console()
            {
                var options = new ScriptOptions();
                var previous = Console.Out;
                var console = new StringWriter();
                Console.SetOut(console);
                try
                {
                    options.AddAssembly(new ClaimsAMissingFile());
                }
                finally
                {
                    Console.SetOut(previous);
                }

                Assert.Contains("[EXCEPTION] ScriptOptions.AddAssemblies: Failed to load assembly ClaimsAMissingFile: ", console.ToString());
            }
        }
    }

    [CollectionDefinition(Name, DisableParallelization = true)]
    public sealed class ConsoleOutputDefinition
    {
        public const string Name = "Console output";
    }
}
