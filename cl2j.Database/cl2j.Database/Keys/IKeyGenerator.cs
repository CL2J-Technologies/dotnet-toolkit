using cl2j.Database.Descriptors;

namespace cl2j.Database.Keys
{
    /// <summary>
    ///     Makes the values of a key column, for <c>Insert</c> and <c>BulkInsert</c> when the column
    ///     is generated, and for <c>NewKey</c>. Derive from <see cref="KeyGenerator{TKey}"/> rather
    ///     than implement this directly.
    /// </summary>
    public interface IKeyGenerator
    {
        /// <summary>
        ///     The type of the values made: the type of the property, or the type its type handler
        ///     stores it as.
        /// </summary>
        Type KeyType { get; }

        /// <summary>A new value for the column, of <see cref="KeyType"/>.</summary>
        object NewKey(ColumnDescriptor column);
    }

    /// <summary>An <see cref="IKeyGenerator"/> of values of <typeparamref name="TKey"/>.</summary>
    public interface IKeyGenerator<TKey> : IKeyGenerator
    {
        /// <summary>A new value for the column.</summary>
        new TKey NewKey(ColumnDescriptor column);
    }
}
