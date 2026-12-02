using System.Collections.Immutable;
using System.Reflection;
using cl2j.Database.DataAnnotations;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace cl2j.Database.Generators.Tests
{
    /// <summary>Runs <see cref="DbReaderGenerator"/> over a piece of source, as the compiler of a consuming project would.</summary>
    internal static class GeneratorHarness
    {
        //The running framework plus cl2j.Database: what a project referencing the package compiles against.
        private static readonly ImmutableArray<MetadataReference> References =
        [
            .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
                .Split(Path.PathSeparator)
                .Where(path => !Path.GetFileName(path).StartsWith("cl2j.", StringComparison.Ordinal))
                .Select(path => MetadataReference.CreateFromFile(path)),
            MetadataReference.CreateFromFile(typeof(TableAttribute).Assembly.Location),
        ];

        private static readonly ImmutableArray<MetadataReference> FrameworkOnly =
            [.. References.Where(r => !r.Display!.EndsWith("cl2j.Database.dll", StringComparison.Ordinal))];

        public sealed record Result(Compilation Input, Compilation Compilation, ImmutableArray<Diagnostic> Diagnostics, ImmutableDictionary<string, string> Sources, GeneratorDriver Driver)
        {
            /// <summary>The generated source of a type, by its name without namespace punctuation (<c>Ns.Product</c> → <c>Ns_Product</c>).</summary>
            public string SourceOf(string type) => Sources[$"DbReader_{type.Replace('.', '_')}.g.cs"];

            public bool HasReaderFor(string type) => Sources.ContainsKey($"DbReader_{type.Replace('.', '_')}.g.cs");
        }

        public static Result Run(string source, bool referenceDatabase = true, LanguageVersion languageVersion = LanguageVersion.Latest)
        {
            var parseOptions = new CSharpParseOptions(languageVersion);
            var compilation = CSharpCompilation.Create(
                "Consumer_" + Guid.NewGuid().ToString("N"),
                [CSharpSyntaxTree.ParseText(source, parseOptions)],
                referenceDatabase ? References : FrameworkOnly,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

            GeneratorDriver driver = CSharpGeneratorDriver.Create(
                [new DbReaderGenerator().AsSourceGenerator()],
                parseOptions: parseOptions,
                driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));
            driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var generatorDiagnostics);

            var sources = driver.GetRunResult().Results
                .SelectMany(r => r.GeneratedSources)
                .ToImmutableDictionary(s => s.HintName, s => s.SourceText.ToString());
            return new Result(compilation, output, generatorDiagnostics, sources, driver);
        }

        /// <summary>Runs the generator and requires the result to compile without a single warning.</summary>
        public static Result RunClean(string source)
        {
            var result = Run(source);
            Assert.Empty(result.Diagnostics);
            var problems = result.Compilation.GetDiagnostics().Where(d => d.Severity >= DiagnosticSeverity.Warning).ToList();
            Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
            return result;
        }

        /// <summary>Compiles the generated result and loads it next to the running cl2j.Database, without running anything in it.</summary>
        public static Assembly Load(Result result)
        {
            using var stream = new MemoryStream();
            var emit = result.Compilation.Emit(stream);
            Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
            return Assembly.Load(stream.ToArray());
        }
    }
}
