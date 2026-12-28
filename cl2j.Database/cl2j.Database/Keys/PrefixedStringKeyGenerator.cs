using cl2j.Database.Descriptors;

namespace cl2j.Database.Keys
{
    /// <summary>
    ///     String keys made of a prefix and the 32 hexadecimal digits of a <see cref="Guid"/>, such as
    ///     <c>ord_</c> and 32 digits: the same shape and length as the keys 6.x made for
    ///     <c>KeyPrefix</c>. The digits are those of a version 7 <see cref="Guid"/> (the default, keys
    ///     with the same prefix sort as text in the order they were made, to the millisecond) or of a
    ///     random one: see <see cref="KeyOrdering"/>.
    /// </summary>
    public sealed class PrefixedStringKeyGenerator : KeyGenerator<string>
    {
        private const int Digits = 32;

        /// <summary>
        ///     A generator whose keys are in time order: <see cref="KeyOrdering.TimeOrdered"/>.
        /// </summary>
        /// <param name="prefix">Written before every key, such as <c>"ord_"</c>.</param>
        /// <exception cref="ArgumentNullException"><paramref name="prefix"/> is <c>null</c>.</exception>
        public PrefixedStringKeyGenerator(string prefix) : this(prefix, KeyOrdering.TimeOrdered)
        {
        }

        /// <summary>
        ///     A generator whose keys are ordered as <paramref name="ordering"/> says.
        /// </summary>
        /// <param name="prefix">Written before every key, such as <c>"ord_"</c>.</param>
        /// <param name="ordering">How the digits after the prefix are made.</param>
        /// <exception cref="ArgumentNullException"><paramref name="prefix"/> is <c>null</c>.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="ordering"/> is not a <see cref="KeyOrdering"/>.</exception>
        public PrefixedStringKeyGenerator(string prefix, KeyOrdering ordering)
        {
            ArgumentNullException.ThrowIfNull(prefix);
            if (!Enum.IsDefined(ordering))
                throw new ArgumentOutOfRangeException(nameof(ordering), ordering, "Not a KeyOrdering.");

            Prefix = prefix;
            Ordering = ordering;
        }

        /// <summary>Written before every key.</summary>
        public string Prefix { get; }

        /// <summary>How the digits after the prefix are made.</summary>
        public KeyOrdering Ordering { get; }

        //The length of a key, which the column has to hold.
        internal int KeyLength => Prefix.Length + Digits;

        /// <inheritdoc/>
        public override string NewKey(ColumnDescriptor column)
            => Prefix + (Ordering == KeyOrdering.Random ? Guid.NewGuid() : Guid.CreateVersion7()).ToString("N");
    }
}
