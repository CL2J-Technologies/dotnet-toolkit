namespace cl2j.Database.Keys
{
    /// <summary>
    ///     Who supplies the value of a key column: the server, a key generator or the caller. Apart
    ///     from whether the column is a key, which <c>IsKey</c> says.
    /// </summary>
    public enum KeySource
    {
        /// <summary>
        ///     Not declared: the source follows from the rest of the declaration. Only on a
        ///     declaration; a <c>ColumnDescriptor</c> never holds it.
        /// </summary>
        Default = 0,

        /// <summary>
        ///     The server: an identity for a single <c>int</c> or <c>long</c> key, written back onto
        ///     the entity after <c>Insert</c>, a column default for a single <c>Guid</c> key. The
        ///     column is left out of <c>Insert</c> and <c>BulkInsert</c>. This is the rule by default:
        ///     a provider can change it, see <c>RelationalCommandBuilder.IsServerSuppliedType</c> and
        ///     <c>HasIdentityReadBack</c>.
        /// </summary>
        Server = 1,

        /// <summary>
        ///     The column's <see cref="IKeyGenerator"/>: <c>Insert</c> and <c>BulkInsert</c> set the
        ///     property from it on every row, replacing a value set before.
        /// </summary>
        Generator = 2,

        /// <summary>
        ///     The caller: the value set on the entity is sent as it is. A key generator, when the
        ///     column has one, only serves <c>NewKey</c>.
        /// </summary>
        Caller = 3
    }
}
