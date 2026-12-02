using System.Collections;

namespace cl2j.Database.Generators
{
    /// <summary>What the generator needs to write one reader. Equatable, so the incremental pipeline can tell when nothing changed.</summary>
    /// <param name="TypeName">The fully qualified type, as written in code (<c>global::Ns.Product</c>).</param>
    /// <param name="MetadataName">The type's name without <c>global::</c>, used to name the generated class.</param>
    /// <param name="Shape">The mapping, in the format of <c>RuntimeRowReader.Shape</c> in cl2j.Database.</param>
    /// <param name="Columns">The columns, in the order of the generated ordinals.</param>
    internal sealed record EntityModel(string TypeName, string MetadataName, string Shape, EquatableArray<ColumnModel> Columns);

    /// <param name="PropertyName">The property as written in code, a keyword escaped with <c>@</c>.</param>
    /// <param name="ColumnName">The column the property maps to.</param>
    /// <param name="Statements">The statements that read the column into <c>v{index}</c>.</param>
    internal sealed record ColumnModel(string PropertyName, string ColumnName, string Statements);

    /// <summary>An immutable array compared by its elements, which a record holding a plain array is not.</summary>
    internal readonly struct EquatableArray<T> : IEquatable<EquatableArray<T>>, IEnumerable<T>
        where T : IEquatable<T>
    {
        private readonly T[]? items;

        public EquatableArray(T[] items) => this.items = items;

        public int Length => items?.Length ?? 0;

        public T this[int index] => items![index];

        public bool Equals(EquatableArray<T> other) => this.SequenceEqual(other);

        public override bool Equals(object? obj) => obj is EquatableArray<T> other && Equals(other);

        public override int GetHashCode()
        {
            var hash = 17;
            foreach (var item in this)
                hash = (hash * 31) + item.GetHashCode();
            return hash;
        }

        public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)(items ?? [])).GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}

namespace System.Runtime.CompilerServices
{
    //Records need it, and .NET Standard 2.0 does not have it.
    internal static class IsExternalInit
    {
    }
}
