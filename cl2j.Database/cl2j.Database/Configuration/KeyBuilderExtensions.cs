using cl2j.Database.Keys;

namespace cl2j.Database.Configuration
{
    /// <summary>
    ///     What only a key of <c>string</c> can be given in code.
    /// </summary>
    public static class KeyBuilderExtensions
    {
        /// <summary>
        ///     The key is generated: <paramref name="prefix"/> and 32 hexadecimal digits, made by a
        ///     <see cref="PrefixedStringKeyGenerator"/>. This is <c>[Column(KeyPrefix = ...)]</c> in code,
        ///     and it replaces the whole key declaration of the property's attribute, as
        ///     <see cref="KeyBuilder{T, TKey}.Generated(IKeyGenerator{TKey})"/> does. The prefix and the
        ///     digits have to fit the <c>Length</c> of the column, which is checked when the table is
        ///     described.
        /// </summary>
        /// <typeparam name="T">The entity.</typeparam>
        /// <param name="key">The key being configured.</param>
        /// <param name="prefix">Written before every key, such as <c>"ord_"</c>.</param>
        /// <param name="ordering">
        ///     How the digits are made: <see cref="KeyOrdering.TimeOrdered"/> (the default) or
        ///     <see cref="KeyOrdering.Random"/>, the keys of 6.x.
        /// </param>
        /// <returns>The builder, to say where the key comes from (<c>FromCaller</c>).</returns>
        public static KeyBuilder<T, string> Prefixed<T>(this KeyBuilder<T, string> key, string prefix, KeyOrdering ordering = KeyOrdering.TimeOrdered) where T : class
        {
            ArgumentNullException.ThrowIfNull(key);
            return key.Generated(new PrefixedStringKeyGenerator(prefix, ordering));
        }
    }
}
