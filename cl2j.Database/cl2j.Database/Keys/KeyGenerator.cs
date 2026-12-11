using cl2j.Database.Descriptors;

namespace cl2j.Database.Keys
{
    /// <summary>
    ///     The base of a key generator of <typeparamref name="TKey"/>: implement
    ///     <see cref="NewKey"/>, and the members of <see cref="IKeyGenerator"/> follow from it.
    /// </summary>
    public abstract class KeyGenerator<TKey> : IKeyGenerator<TKey>
    {
        /// <summary><typeparamref name="TKey"/>.</summary>
        public Type KeyType => typeof(TKey);

        /// <inheritdoc/>
        public abstract TKey NewKey(ColumnDescriptor column);

        object IKeyGenerator.NewKey(ColumnDescriptor column) => NewKey(column)!;
    }
}
