using cl2j.Database.Keys;

namespace cl2j.Database.Configuration
{
    /// <summary>
    ///     Where the value of a key of <typeparamref name="T"/> comes from, given in code. Calling any
    ///     of these replaces the whole key declaration of the property's attribute (<c>Key</c>,
    ///     <c>KeyPrefix</c>, <c>KeySource</c>, <c>KeyGenerator</c>); calling none keeps it. The rules
    ///     are those of <c>KeySource</c> and <c>KeyGenerator</c> on <c>[Column]</c>, checked when the
    ///     database is created. Returned by <see cref="EntityBuilder{T}.Key{TKey}"/>.
    /// </summary>
    /// <typeparam name="T">The entity.</typeparam>
    /// <typeparam name="TKey">The type of the key property.</typeparam>
    public sealed class KeyBuilder<T, TKey> where T : class
    {
        private readonly ColumnConfiguration column;

        internal KeyBuilder(ColumnConfiguration column)
        {
            this.column = column;
        }

        /// <summary>
        ///     The server supplies the value: an identity for a single <c>int</c> or <c>long</c> key, a
        ///     column default for a single <c>Guid</c> key. Any other key, a part of a composite key
        ///     or a key with a generator makes creating the database fail. Those are the types the
        ///     server supplies by default; see <c>RelationalCommandBuilder.IsServerSuppliedType</c> and
        ///     <c>HasIdentityReadBack</c>.
        /// </summary>
        /// <returns>This builder.</returns>
        public KeyBuilder<T, TKey> FromServer()
        {
            column.KeySource = KeySource.Server;
            return this;
        }

        /// <summary>
        ///     The caller supplies the value: the one set on the entity is sent as it is. With
        ///     <c>Generated</c> as well, the generator only serves <c>NewKey</c>.
        /// </summary>
        /// <returns>This builder.</returns>
        public KeyBuilder<T, TKey> FromCaller()
        {
            column.KeySource = KeySource.Caller;
            return this;
        }

        /// <summary>
        ///     <paramref name="generator"/> makes the value: <c>Insert</c> and <c>BulkInsert</c> set
        ///     the property from it on every row, unless <see cref="FromCaller"/> is called as well,
        ///     and <c>NewKey</c> asks it.
        /// </summary>
        /// <param name="generator">
        ///     The generator, used by every operation on this entity and database, from several
        ///     threads at once: it must be thread-safe.
        /// </param>
        /// <returns>This builder.</returns>
        public KeyBuilder<T, TKey> Generated(IKeyGenerator<TKey> generator)
        {
            ArgumentNullException.ThrowIfNull(generator);
            column.KeyGenerator = generator;
            column.KeyGeneratorType = generator.GetType();
            return this;
        }

        /// <summary>
        ///     <see cref="Generated(IKeyGenerator{TKey})"/> with a generator of type
        ///     <typeparamref name="TGenerator"/>: the one registered in the service provider of the
        ///     database, else one made with its services (<c>ActivatorUtilities</c>). It is resolved
        ///     once per database, when the database is created, and kept: every entity of the database
        ///     configured with the type shares it, also after the provider is disposed, from several
        ///     threads at once: it must be thread-safe. This is the way to take a key generator from
        ///     the service provider; one named on <c>[Column(KeyGenerator = ...)]</c> never is, and
        ///     it does not share an instance with one.
        /// </summary>
        /// <typeparam name="TGenerator">The type of the generator.</typeparam>
        /// <returns>This builder.</returns>
        public KeyBuilder<T, TKey> Generated<TGenerator>() where TGenerator : IKeyGenerator<TKey>
        {
            column.KeyGenerator = null;
            column.KeyGeneratorType = typeof(TGenerator);
            return this;
        }
    }
}
