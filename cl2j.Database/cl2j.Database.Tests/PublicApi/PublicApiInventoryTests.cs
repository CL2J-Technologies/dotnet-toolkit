using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Xunit;

namespace cl2j.Database.Tests.PublicApi
{
    /// <summary>
    ///     Pins the public API of each Database package to a list checked in next to this file, one
    ///     line per type and member. A change to the API fails here until the list is regenerated, so
    ///     the change shows up in the pull request as a diff of that list, where it is reviewed.
    ///     To regenerate: run these tests with <c>CL2J_UPDATE_PUBLIC_API=1</c>.
    /// </summary>
    public class PublicApiInventoryTests
    {
        private const string UpdateVariable = "CL2J_UPDATE_PUBLIC_API";
        private const int MaxReportedLines = 200;

        [Theory]
        [InlineData("cl2j.Database")]
        [InlineData("cl2j.Database.SqlServer")]
        [InlineData("cl2j.Database.MySql")]
        [InlineData("cl2j.Database.PostgreSql")]
        [InlineData("cl2j.Database.SqlServer.Maintenance")]
        public void Each_assembly_matches_its_checked_in_public_api(string assemblyName)
        {
            var fileName = assemblyName + ".api.txt";
            var path = Path.Combine(ListFolder(), fileName);
            var actual = PublicApiFormatter.Format(Assembly.Load(assemblyName));

            if (Environment.GetEnvironmentVariable(UpdateVariable) == "1")
            {
                // "\n" whatever the platform, and no byte order mark: the file is the same on
                // Windows and Linux, so a regeneration on either changes nothing by itself.
                File.WriteAllText(path, string.Concat(actual.Select(l => l + "\n")), new UTF8Encoding(false));
                return;
            }

            var expected = File.Exists(path)
                ? File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n', StringSplitOptions.RemoveEmptyEntries)
                : [];

            var added = actual.Except(expected, StringComparer.Ordinal).Select(l => "+ " + l).ToList();
            var gone = expected.Except(actual, StringComparer.Ordinal).Select(l => "- " + l).ToList();
            if (added.Count == 0 && gone.Count == 0 && expected.SequenceEqual(actual, StringComparer.Ordinal))
                return;

            var report = new StringBuilder()
                .Append(assemblyName).Append(": the public API differs from ").Append(fileName)
                .Append(" (").Append(added.Count).Append(" new, ").Append(gone.Count).Append(" gone")
                .Append(added.Count == 0 && gone.Count == 0 ? ", same lines in another order" : "")
                .Append("). If the change is intended, run the tests with ").Append(UpdateVariable)
                .Append("=1 and commit the updated list; the pull request shows its diff.");
            var lines = added.Concat(gone).ToList();
            foreach (var line in lines.Take(MaxReportedLines))
                report.Append('\n').Append(line);
            if (lines.Count > MaxReportedLines)
                report.Append("\n... and ").Append(lines.Count - MaxReportedLines).Append(" more");
            Assert.Fail(report.ToString());
        }

        /// <summary>
        ///     The folder of this source file, where the lists live. A local build records the real
        ///     path of the file. A CI build (ContinuousIntegrationBuild) records a mapped one such as
        ///     <c>/_/cl2j.Database/...</c>, which does not exist on disk: the folder is then found from
        ///     the test project, which the build output sits under.
        /// </summary>
        private static string ListFolder([CallerFilePath] string sourceFile = "")
        {
            var folder = Path.GetDirectoryName(sourceFile)!;
            if (Directory.Exists(folder))
                return folder;

            for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "cl2j.Database.Tests.csproj")))
                    return Path.Combine(directory.FullName, Path.GetFileName(folder));
            }

            throw new DirectoryNotFoundException($"Neither {folder} nor a cl2j.Database.Tests project above {AppContext.BaseDirectory} exists.");
        }
    }
}
