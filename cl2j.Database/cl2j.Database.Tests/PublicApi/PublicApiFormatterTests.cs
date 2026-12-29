using System.Diagnostics.CodeAnalysis;
using Xunit;

namespace cl2j.Database.Tests.PublicApi
{
    /// <summary>
    ///     The lines <see cref="PublicApiFormatter" /> writes, one fixture type per shape that matters:
    ///     what is listed, what is left out, and how each signature reads.
    /// </summary>
    [SuppressMessage("Performance", "CA1812", Justification = "The fixture types are read through reflection, never instantiated.")]
    [SuppressMessage("Performance", "CA1852", Justification = "Whether a fixture type is sealed is part of what is tested.")]
    [SuppressMessage("Performance", "CA1822", Justification = "The fixture members are instance members on purpose: their modifiers are what is tested.")]
    [SuppressMessage("Design", "CA1034", Justification = "The fixture types are nested on purpose, to keep them out of the test namespace.")]
    public class PublicApiFormatterTests
    {
        private const string P = "cl2j.Database.Tests.PublicApi.PublicApiFormatterTests.";
        private const string X = "cl2j.Database.Tests.PublicApi.PublicApiFormatterExtensionFixture";

        [Fact]
        public void A_class_lists_its_public_and_protected_members_but_not_internal_ones_nor_explicit_implementations()
        {
            Assert.Equal(
            [
                $"ctor public {P}Sample()",
                $"method protected virtual void {P}Sample.OnChanged()",
                $"method public T? {P}Sample.Find<T>(string? name = null) where T : class",
                $"type private class {P}Sample : System.IDisposable",
            ], PublicApiFormatter.FormatType(typeof(Sample)));
        }

        [Fact]
        public void An_enum_lists_its_values_with_their_numbers()
        {
            Assert.Equal(
            [
                $"enum-value {P}Level.High = 5",
                $"enum-value {P}Level.Low = 1",
                $"type private enum {P}Level : int",
            ], PublicApiFormatter.FormatType(typeof(Level)));
        }

        [Fact]
        public void A_record_lists_what_was_written_and_not_what_the_compiler_generated()
        {
            Assert.Equal(
            [
                $"ctor public {P}Point(int X, string? Label)",
                $"property public int {P}Point.X {{ get; init; }}",
                $"property public string? {P}Point.Label {{ get; init; }}",
                $"type private record {P}Point : System.IEquatable<{P}Point>",
            ], PublicApiFormatter.FormatType(typeof(Point)));
        }

        [Fact]
        public void Extension_methods_show_this_and_each_parameter_passing_mode()
        {
            Assert.Equal(
            [
                $"method public static bool {X}.TryRead(this string text, ref int position, out string? token, in System.DateTime at, params object?[] values)",
                $"method public static void {X}.Wait(this string text, System.DayOfWeek day = System.DayOfWeek.Friday, char separator = ',', double ratio = 0.5, System.Threading.CancellationToken cancellationToken = default)",
                $"type internal static class {X}",
            ], PublicApiFormatter.FormatType(typeof(PublicApiFormatterExtensionFixture)));
        }

        [Fact]
        public void Fields_events_and_properties_show_their_modifiers_values_and_accessors()
        {
            Assert.Equal(
            [
                $"ctor protected {P}Members(string name)",
                $"event public System.EventHandler? {P}Members.Changed",
                $"field public const int {P}Members.Max = 10",
                $"field public const string {P}Members.Prefix = \"p_\"",
                $"field public static readonly string {P}Members.Default",
                $"method public void {P}Members.Raise()",
                $"property public int {P}Members.Count {{ get; protected set; }}",
                $"property public required string {P}Members.Name {{ get; init; }}",
                $"property public static System.Collections.Generic.IReadOnlyList<string?> {P}Members.All {{ get; }}",
                $"property public string {P}Members.this[int index] {{ get; }}",
                $"type private class {P}Members",
            ], PublicApiFormatter.FormatType(typeof(Members)));
        }

        [Fact]
        public void Generic_constraints_are_written_in_full()
        {
            Assert.Equal(
            [
                $"ctor public {P}Box<TKey, TValue, TItem>()",
                $"method public System.Collections.Generic.Dictionary<TKey, TValue?> {P}Box<TKey, TValue, TItem>.Map<TOther>(TOther? other) where TOther : class?, System.IComparable<TOther>",
                $"type private sealed class {P}Box<TKey, TValue, TItem> where TKey : notnull where TValue : struct where TItem : new()",
            ], PublicApiFormatter.FormatType(typeof(Box<,,>)));
        }

        [Fact]
        public void Overrides_abstract_members_and_sealed_overrides_are_told_apart()
        {
            Assert.Equal(
            [
                $"ctor protected {P}Shape()",
                $"method public abstract double {P}Shape.Area()",
                $"method public override string {P}Shape.ToString()",
                $"type private abstract class {P}Shape",
            ], PublicApiFormatter.FormatType(typeof(Shape)));
            Assert.Equal(
            [
                $"ctor public {P}Square()",
                $"method public override double {P}Square.Area()",
                $"method public sealed override string {P}Square.ToString()",
                $"type private class {P}Square : {P}Shape",
            ], PublicApiFormatter.FormatType(typeof(Square)));
        }

        [Fact]
        public void Interfaces_structs_and_delegates_read_like_their_declarations()
        {
            Assert.Equal(
            [
                $"method public System.Threading.Tasks.Task<string?> {P}IStore.ReadAsync(int id)",
                $"method public static abstract {P}IStore {P}IStore.Create()",
                $"property public string {P}IStore.Name {{ get; }}",
                $"type private interface {P}IStore : System.IDisposable",
            ], PublicApiFormatter.FormatType(typeof(IStore)));
            Assert.Equal(
            [
                $"ctor public {P}Pair(int left)",
                $"field public readonly int {P}Pair.Left",
                $"method public int {P}Pair.Sum()",
                $"type private readonly struct {P}Pair",
            ], PublicApiFormatter.FormatType(typeof(Pair)));
            Assert.Equal(
            [
                $"type private delegate bool {P}Filter(string? value, int[] positions)",
            ], PublicApiFormatter.FormatType(typeof(Filter)));
        }

        [Fact]
        public void An_unconstrained_type_parameter_is_nullable_only_where_it_is_written_so()
        {
            Assert.Equal(
            [
                $"method public static System.Collections.Generic.List<T> {P}Generics.Plain<T>(object? param = null)",
                $"method public static System.Collections.Generic.List<T?> {P}Generics.Annotated<T>(T value)",
                $"method public static System.ValueTuple<T, string?> {P}Generics.Pair<T>(T? value, System.Collections.Generic.KeyValuePair<string, T?>[]? entries, int? count)",
                $"type private static class {P}Generics",
            ], PublicApiFormatter.FormatType(typeof(Generics)));
        }

        [Fact]
        public void An_interface_a_caller_cannot_see_is_left_out_of_the_base_list()
        {
            Assert.Equal(
            [
                $"ctor public {P}Hiding()",
                $"method public void {P}Hiding.Dispose()",
                $"type private class {P}Hiding : System.IDisposable",
            ], PublicApiFormatter.FormatType(typeof(Hiding)));
        }

        [Fact]
        public void An_assembly_lists_only_its_public_types_sorted_ordinally()
        {
            var lines = PublicApiFormatter.Format(typeof(DatabaseExtensions).Assembly);

            Assert.Equal(lines.Order(StringComparer.Ordinal), lines);
            Assert.All(lines.Where(l => l.StartsWith("type ", StringComparison.Ordinal)), l => Assert.StartsWith("type public ", l, StringComparison.Ordinal));
            Assert.Contains("type public static class cl2j.Database.DatabaseExtensions", lines);
            // An internal type of the package, absent: the JSON options and the constants are not public.
            Assert.DoesNotContain(lines, l => l.Contains("cl2j.Database.Helpers.ParameterTyping ", StringComparison.Ordinal));
            Assert.DoesNotContain(lines, l => l.Contains("cl2j.Database.TableOperations", StringComparison.Ordinal));
            Assert.DoesNotContain(lines, l => l.Contains("cl2j.Database.JsonColumnText", StringComparison.Ordinal));
        }

        private static class Generics
        {
            public static List<T> Plain<T>(object? param = null) => param is null ? [] : [];

            public static List<T?> Annotated<T>(T value) => [value];

            public static (T, string?) Pair<T>(T? value, KeyValuePair<string, T?>[]? entries, int? count) => (value!, $"{entries?.Length}{count}");
        }

        private interface IHidden;

        private class Hiding : IDisposable, IHidden
        {
            public void Dispose() { }
        }

        private class Sample : IDisposable
        {
            public T? Find<T>(string? name = null) where T : class => name is null ? null : default;

            protected virtual void OnChanged() { }

            internal void Hidden() { }

            void IDisposable.Dispose() { }
        }

        private enum Level
        {
            Low = 1,
            High = 5,
        }

        private record Point(int X, string? Label);

        private class Members
        {
            public const int Max = 10;
            public const string Prefix = "p_";
            public static readonly string Default = "d";

            protected Members(string name) => Name = name;

            public event EventHandler? Changed;

            public static IReadOnlyList<string?> All => [];

            public int Count { get; protected set; }

            public required string Name { get; init; }

            public string this[int index] => Name + index;

            internal int Hidden { get; set; }

            public void Raise() => Changed?.Invoke(this, EventArgs.Empty);
        }

        private sealed class Box<TKey, TValue, TItem> where TKey : notnull where TValue : struct where TItem : new()
        {
            public Dictionary<TKey, TValue?> Map<TOther>(TOther? other) where TOther : class?, IComparable<TOther> => other is null ? [] : [];
        }

        private abstract class Shape
        {
            public abstract double Area();

            public override string ToString() => "shape";
        }

        private class Square : Shape
        {
            public override double Area() => 1;

            public sealed override string ToString() => "square";
        }

        private interface IStore : IDisposable
        {
            string Name { get; }

            Task<string?> ReadAsync(int id);

            static abstract IStore Create();
        }

        private readonly struct Pair
        {
            public readonly int Left;

            public Pair(int left) => Left = left;

            public int Sum() => Left;
        }

        private delegate bool Filter(string? value, int[] positions);
    }

    /// <summary>
    ///     Extension methods for <see cref="PublicApiFormatterTests" />: C# only allows them in a
    ///     top-level static class.
    /// </summary>
    internal static class PublicApiFormatterExtensionFixture
    {
        public static bool TryRead(this string text, ref int position, out string? token, in DateTime at, params object?[] values)
        {
            token = text + position + at + values.Length;
            return true;
        }

        public static void Wait(this string text, DayOfWeek day = DayOfWeek.Friday, char separator = ',', double ratio = 0.5, CancellationToken cancellationToken = default)
            => _ = (text, day, separator, ratio, cancellationToken);
    }
}
