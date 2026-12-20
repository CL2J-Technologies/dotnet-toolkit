namespace cl2j.Database.Keys
{
    /// <summary>
    ///     How the 32 digits of a <see cref="PrefixedStringKeyGenerator"/> key are made.
    /// </summary>
    public enum KeyOrdering
    {
        /// <summary>
        ///     The digits of a version 7 <see cref="Guid"/>: the first of them are the time the key was
        ///     made, to the millisecond, so keys with the same prefix sort as text in the order they were
        ///     made, and new rows go to the end of the primary key's index. The first digits after the
        ///     prefix are then <b>not unique</b>: many keys made in the same millisecond share them. The
        ///     default.
        /// </summary>
        TimeOrdered = 0,

        /// <summary>
        ///     The digits of a random <see cref="Guid"/> (<c>Guid.NewGuid().ToString("N")</c>): the keys
        ///     of 6.x. They do not sort in the order they were made, and any part of one is as unique as
        ///     any other.
        /// </summary>
        Random = 1
    }
}
