using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     Holds what a documentation sample prints against what its page says it prints: the comment of each
    ///     <c>Console.WriteLine(x); // expected</c> of its fence, in order. The expected values are read from
    ///     the page, so a page that states something else fails the run of its sample.
    ///     <para>
    ///         A comment states the whole line, or the line followed by <c>:</c> and why, or <c>names X</c> for
    ///         a line that holds <c>X</c>. A statement inside a loop may print several lines.
    ///     </para>
    /// </summary>
    public static class PrintedStatements
    {
        private static readonly AsyncLocal<StringWriter?> Captured = new();
        private static readonly Lazy<Dictionary<string, string[]>> Pages = new(ReadPages);

        static PrintedStatements() => Console.SetOut(new Router(Console.Out));

        /// <summary>Runs the sample and compares what it prints with what its fence states.</summary>
        public static async Task Run(string sample, Func<Task> run)
        {
            var output = new StringWriter();
            Captured.Value = output;
            try
            {
                await run();
            }
            finally
            {
                Captured.Value = null;
            }

            var expected = Pages.Value.GetValueOrDefault(sample, []);
            if (expected.Length == 0)
                return;

            var printed = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            Assert.True(Matches(expected, printed),
                $"The page of the sample {sample} states that it prints [{string.Join(" | ", expected)}], and it printed [{string.Join(" | ", printed)}].");
        }

        //Each printed line states the current statement or the next one, and every statement has a line.
        private static bool Matches(string[] expected, string[] printed)
        {
            var reached = new HashSet<int>();
            for (var i = 0; i < printed.Length; i++)
            {
                var next = new HashSet<int>();
                foreach (var at in i == 0 ? [-1] : reached)
                {
                    if (at >= 0 && States(expected[at], printed[i]))
                        next.Add(at);
                    if (at + 1 < expected.Length && States(expected[at + 1], printed[i]))
                        next.Add(at + 1);
                }

                reached = next;
            }

            return reached.Contains(expected.Length - 1);
        }

        private static bool States(string statement, string line)
            => statement == line
               || statement.StartsWith(line + ": ", StringComparison.Ordinal)
               || (statement.StartsWith("names ", StringComparison.Ordinal) && line.Contains(statement["names ".Length..], StringComparison.Ordinal));

        private static Dictionary<string, string[]> ReadPages()
        {
            var folder = AppContext.BaseDirectory;
            while (folder is not null && !Directory.Exists(Path.Combine(folder, "cl2j.Database.IntegrationTests.Shared")))
                folder = Path.GetDirectoryName(folder);

            var pages = Directory.GetFiles(Path.Combine(folder!, "docs"), "*.md", SearchOption.AllDirectories)
                .Concat(Directory.GetDirectories(folder!).Select(d => Path.Combine(d, "README.md")).Where(File.Exists))
                .Append(Path.Combine(folder!, "README.md"));

            var statements = new Dictionary<string, string[]>();
            foreach (var page in pages)
            {
                foreach (Match fence in Regex.Matches(File.ReadAllText(page), @"<!-- compiled: (\w+)[^\n]*-->\s*\n\s*```(?:cs|csharp)\s*\n(.*?)\n\s*```", RegexOptions.Singleline))
                {
                    statements[fence.Groups[1].Value] = [.. Regex.Matches(fence.Groups[2].Value, @"Console\.WriteLine\(.*\);[ \t]*//[ \t]*([^\r\n]*)")
                        .Select(m => m.Groups[1].Value.Trim())];
                }
            }

            return statements;
        }

        //The console is one for the process: what a test writes goes to it, what is captured stays with its test.
        private sealed class Router(TextWriter console) : TextWriter
        {
            public override Encoding Encoding => console.Encoding;

            public override void Write(char value) => (Captured.Value ?? console).Write(value);

            public override void Write(string? value) => (Captured.Value ?? console).Write(value);

            public override void WriteLine(string? value) => (Captured.Value ?? console).WriteLine(value);
        }
    }
}
