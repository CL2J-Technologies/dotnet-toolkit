using cl2j.Database.Descriptors;

namespace cl2j.Database.Keys
{
    /// <summary>
    ///     Makes the values of a key column, for <c>Insert</c> and <c>BulkInsert</c> when the column
    ///     is generated, and for <c>NewKey</c>. Derive from <see cref="KeyGenerator{TKey}"/> rather
    ///     than implement this directly.
    ///
    ///     <para>
    ///     A generator is resolved once per entity and database, when the descriptor of the entity is
    ///     built, and that one instance then serves every operation on the entity in that database,
    ///     from several threads at once: it must be thread-safe.
    ///     </para>
    ///
    ///     <para>
    ///     A generator an attribute names by type, made with its parameterless constructor when the
    ///     service provider of the database does not hold one, may be made more than once when the
    ///     entity is first described on several threads at once; one instance is kept. Its
    ///     constructor must have no side effects.
    ///     </para>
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

    /// <summary>
    ///     An <see cref="IKeyGenerator"/> of values of <typeparamref name="TKey"/>. Resolved once per
    ///     entity and database and used from several threads at once: it must be thread-safe.
    /// </summary>
    public interface IKeyGenerator<TKey> : IKeyGenerator
    {
        /// <summary>A new value for the column.</summary>
        new TKey NewKey(ColumnDescriptor column);
    }
}
