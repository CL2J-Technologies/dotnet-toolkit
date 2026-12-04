using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace cl2j.Database.Generators
{
    /// <summary>
    ///     Writes, at build time, the row reader of every entity the project declares, so that
    ///     cl2j.Database needs no compiler at run time (#83, #42).
    ///
    ///     <para>
    ///     An entity is a class or struct with <c>[Table]</c>, with a <c>[Column]</c> property, or passed
    ///     explicitly as a type argument to a generic method of cl2j.Database (<c>Query&lt;Client&gt;</c>).
    ///     Each reader registers itself from a module initializer; cl2j.Database uses it after checking
    ///     that the mapping it was generated from is still the type's mapping.
    ///     </para>
    /// </summary>
    [Generator(LanguageNames.CSharp)]
    public sealed class DbReaderGenerator : IIncrementalGenerator
    {
        private const string TableAttribute = "cl2j.Database.DataAnnotations.TableAttribute";
        private const string ColumnAttribute = "cl2j.Database.DataAnnotations.ColumnAttribute";
        private const string Registry = "cl2j.Database.Helpers.GeneratedDbReaders";
        private const string ModuleInitializer = "System.Runtime.CompilerServices.ModuleInitializerAttribute";

        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var tables = context.SyntaxProvider.ForAttributeWithMetadataName(
                TableAttribute,
                static (node, _) => node is TypeDeclarationSyntax,
                static (ctx, ct) => EntityAnalyzer.Analyze((INamedTypeSymbol)ctx.TargetSymbol, ct));

            var columns = context.SyntaxProvider.ForAttributeWithMetadataName(
                ColumnAttribute,
                static (node, _) => node is PropertyDeclarationSyntax,
                static (ctx, ct) => EntityAnalyzer.Analyze(ctx.TargetSymbol.ContainingType, ct));

            var calls = context.SyntaxProvider
                .CreateSyntaxProvider(static (node, _) => IsGenericInvocation(node), static (ctx, ct) => CallSiteEntities(ctx, ct))
                .SelectMany(static (models, _) => models);

            //Only for a project that references a cl2j.Database with the registry, in C# 9 or later on a
            //target that has module initializers: the generated code would not compile anywhere else.
            var enabled = context.CompilationProvider.Select(static (compilation, _) =>
                compilation is CSharpCompilation { LanguageVersion: >= LanguageVersion.CSharp9 }
                && compilation.GetTypeByMetadataName(Registry) is not null
                && compilation.GetTypeByMetadataName(ModuleInitializer) is not null);

            var entities = tables.Collect()
                .Combine(columns.Collect())
                .Combine(calls.Collect())
                .Combine(enabled);

            context.RegisterSourceOutput(entities, static (spc, source) =>
            {
                var (((fromTables, fromColumns), fromCalls), isEnabled) = source;
                if (!isEnabled)
                    return;
                Emit(spc, fromTables.Concat(fromColumns).Concat(fromCalls));
            });
        }

        //Explicit type arguments only (Query<Client>(...)): a cheap syntactic filter before any binding.
        private static bool IsGenericInvocation(SyntaxNode node)
            => node is InvocationExpressionSyntax
            {
                Expression: GenericNameSyntax
                    or MemberAccessExpressionSyntax { Name: GenericNameSyntax }
                    or MemberBindingExpressionSyntax { Name: GenericNameSyntax }
            };

        private static ImmutableArray<EntityModel> CallSiteEntities(GeneratorSyntaxContext context, CancellationToken cancellationToken)
        {
            if (context.SemanticModel.GetSymbolInfo(context.Node, cancellationToken).Symbol is not IMethodSymbol method
                || !IsDatabaseNamespace(method.ContainingType?.ContainingNamespace))
                return ImmutableArray<EntityModel>.Empty;

            var builder = ImmutableArray.CreateBuilder<EntityModel>();
            foreach (var argument in method.TypeArguments)
            {
                //Declared in this project's source: an entity of another assembly gets its reader there.
                if (argument is INamedTypeSymbol { DeclaringSyntaxReferences.Length: > 0 } type
                    && EntityAnalyzer.Analyze(type, cancellationToken) is { } model)
                    builder.Add(model);
            }
            return builder.ToImmutable();
        }

        private static bool IsDatabaseNamespace(INamespaceSymbol? ns)
        {
            var name = ns?.ToDisplayString();
            return name is not null && (name == "cl2j.Database" || name.StartsWith("cl2j.Database.", StringComparison.Ordinal));
        }

        private static void Emit(SourceProductionContext context, IEnumerable<EntityModel?> models)
        {
            var classNames = new HashSet<string>(StringComparer.Ordinal);
            var written = new HashSet<string>(StringComparer.Ordinal);

            foreach (var model in models.Where(m => m is not null).OrderBy(m => m!.MetadataName, StringComparer.Ordinal))
            {
                if (!written.Add(model!.TypeName))
                    continue;

                //Two names that differ only by punctuation (A.B_C and A_B.C) get distinct classes.
                var baseName = EntityAnalyzer.ClassNameOf(model.MetadataName);
                var className = baseName;
                for (var n = 2; !classNames.Add(className); ++n)
                    className = baseName + "_" + n;

                context.AddSource(className + ".g.cs", ReaderSource.Write(model, className));
            }
        }
    }

    internal static class ReaderSource
    {
        private static readonly string Version = typeof(DbReaderGenerator).Assembly.GetName().Version?.ToString() ?? "0.0.0.0";

        public static string Write(EntityModel model, string className)
        {
            var sb = new StringBuilder();
            sb.Append("// <auto-generated/>\n");
            sb.Append("// The row reader of ").Append(model.MetadataName).Append(", written by cl2j.Database.Generators.\n");
            sb.Append("#nullable disable\n");
            sb.Append("#pragma warning disable\n\n");
            sb.Append("namespace cl2j.Database.Generated\n{\n");
            sb.Append("    [global::System.CodeDom.Compiler.GeneratedCode(\"cl2j.Database.Generators\", \"").Append(Version).Append("\")]\n");
            sb.Append("    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]\n");
            sb.Append("    internal static class ").Append(className).Append("\n    {\n");

            sb.Append("        private const string Shape = ").Append(Literal(model.Shape)).Append(";\n\n");

            sb.Append("        private static readonly string[] ColumnNames =\n        {\n");
            foreach (var column in model.Columns)
                sb.Append("            ").Append(Literal(column.ColumnName)).Append(",\n");
            sb.Append("        };\n\n");

            sb.Append("        [global::System.Runtime.CompilerServices.ModuleInitializer]\n");
            sb.Append("        internal static void Register()\n");
            sb.Append("            => global::cl2j.Database.Helpers.GeneratedDbReaders.Register<").Append(model.TypeName).Append(">(Shape, ColumnNames, Read);\n\n");

            sb.Append("        internal static ").Append(model.TypeName).Append(" Read(global::System.Data.Common.DbDataReader reader, int[] ordinals, object[] handlers)\n        {\n");
            foreach (var column in model.Columns)
                sb.Append("            ").Append(column.Statements).Append('\n');
            sb.Append("\n            return new ").Append(model.TypeName).Append("\n            {\n");
            for (var i = 0; i < model.Columns.Length; ++i)
                sb.Append("                ").Append(model.Columns[i].PropertyName).Append(" = v").Append(i).Append(",\n");
            sb.Append("            };\n");
            sb.Append("        }\n");
            sb.Append("    }\n}\n");
            return sb.ToString();
        }

        private static string Literal(string value)
            => Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(value, quote: true);
    }
}
