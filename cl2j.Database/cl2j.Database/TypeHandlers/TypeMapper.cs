using cl2j.Database.Descriptors;

namespace cl2j.Database.TypeHandlers
{
    /// <summary>
    ///     Decides, column by column, how a property is stored: the type of its column and, when the
    ///     built-in conversions do not do, the handler that converts it. Replace or extend the mapper
    ///     of a database with <c>UseTypeMapper</c>; a provider supplies its own by overriding
    ///     <c>RelationalCommandBuilder.CreateTypeMapper</c>.
    /// </summary>
    /// <remarks>
    ///     Each column of a database is asked about at most once for each method, and the answer is
    ///     kept as long as the descriptor. One instance serves every connection of its database, so it
    ///     must be safe to call from several threads. A <c>Json</c> column asks no mapper.
    /// </remarks>
    public abstract class TypeMapper
    {
        /// <summary>
        ///     The handler of the column, asked when the column is described; <c>null</c> for the
        ///     built-in conversions. Its <see cref="TypeHandler.ClrType"/> must be the type of the
        ///     property, or the type it wraps when that is a <see cref="Nullable{T}"/>.
        /// </summary>
        /// <param name="column">The column, described apart from its handler.</param>
        public abstract TypeHandler? GetHandler(ColumnDescriptor column);

        /// <summary>
        ///     The column type <c>CREATE TABLE</c> declares, without <c>DEFAULT</c>; <c>null</c> when
        ///     there is none, which fails <c>CREATE TABLE</c>. A <c>TypeName</c> on the property wins,
        ///     and the method is then not called. What is returned also counts as the declared type
        ///     where a parameter or a bulk insert depends on it, unless it is what the provider would
        ///     have answered for a column nobody declared. It is asked when something first needs it,
        ///     which need not be <c>CREATE TABLE</c>; an exception thrown here surfaces only there.
        /// </summary>
        /// <param name="column">The column, with its handler.</param>
        public abstract string? GetColumnType(ColumnDescriptor column);
    }

    /// <summary>
    ///     A mapper that forwards both questions to another, to override one of them.
    /// </summary>
    public abstract class DelegatingTypeMapper : TypeMapper
    {
        private readonly TypeMapper inner;

        /// <param name="inner">The mapper that answers what is not overridden.</param>
        protected DelegatingTypeMapper(TypeMapper inner)
        {
            ArgumentNullException.ThrowIfNull(inner);
            this.inner = inner;
        }

        /// <inheritdoc/>
        public override TypeHandler? GetHandler(ColumnDescriptor column) => inner.GetHandler(column);

        /// <inheritdoc/>
        public override string? GetColumnType(ColumnDescriptor column) => inner.GetColumnType(column);
    }
}
