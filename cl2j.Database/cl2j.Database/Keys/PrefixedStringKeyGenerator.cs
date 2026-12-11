using cl2j.Database.Descriptors;

namespace cl2j.Database.Keys
{
    /// <summary>
    ///     String keys made of a prefix and the 32 hexadecimal digits of a version 7 Guid: as long as
    ///     the keys of <c>GuidIdentifierGenerator</c> with the same prefix. Keys with the same prefix
    ///     sort as text in the order they were made, to the millisecond.
    /// </summary>
    /// <param name="prefix">Written before every key, such as <c>"ord_"</c>.</param>
    public sealed class PrefixedStringKeyGenerator(string prefix) : KeyGenerator<string>
    {
        /// <inheritdoc/>
        public override string NewKey(ColumnDescriptor column) => prefix + Guid.CreateVersion7().ToString("N");
    }
}
