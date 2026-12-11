using cl2j.Database.Descriptors;

namespace cl2j.Database.Keys
{
    /// <summary>
    ///     Makes the values of a key column, for <c>Insert</c> and <c>BulkInsert</c> when the column
    ///     is generated, and for <c>NewKey</c>. Derive from <see cref="KeyGenerator{TKey}"/> rather
    ///     than implement this directly.
    ///
    ///     <para>
    ///     A database holds one instance per generator type and route. An attribute-named type is
    ///     shared by every entity of the database that names it on an attribute; a type given in code
    ///     with <c>Generated&lt;TGenerator&gt;()</c> is shared by the entities configured that way.
    ///     The two routes do not share an instance. The instance serves every operation on those
    ///     entities, from several threads at once: it must be thread-safe.
    ///     </para>
    ///
    ///     <para>
    ///     A generator an attribute names by type is made with its public parameterless constructor,
    ///     exactly once per database, on its first use there; it is never taken from the service
    ///     provider. A generator that needs services is named in code, with
    ///     <c>Entity&lt;T&gt;().Key(...).Generated&lt;TGenerator&gt;()</c>, which resolves it from the
    ///     service provider of the database when the database is created.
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
