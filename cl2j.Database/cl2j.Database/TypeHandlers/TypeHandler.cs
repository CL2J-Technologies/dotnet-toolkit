using System.Data.Common;
using cl2j.Database.Descriptors;
using cl2j.Database.Helpers;

namespace cl2j.Database.TypeHandlers
{
    /// <summary>
    ///     Converts a property type to and from a <em>stored type</em>, so that a column can be
    ///     declared, bound, bulk inserted and read for a type no provider knows, or stored differently
    ///     for one it does. Derive from <see cref="TypeHandler{T, TStored}"/> and register it on a
    ///     database with <c>AddTypeHandler</c>.
    /// </summary>
    public abstract class TypeHandler
    {
        private protected TypeHandler()
        {
        }

        /// <summary>The type of the property this handler serves. The match is exact.</summary>
        public abstract Type ClrType { get; }

        /// <summary>The type the database sees: any type, one only the provider knows included.</summary>
        public abstract Type StoredType { get; }

        //ToStored, for a value known only as an object. It must be an instance of ClrType.
        internal abstract object? ToStoredValue(object value);

        //FromStored, for what a server or an identifier generator hands over: converted to the stored
        //type first, since an identity comes back in the server's own type.
        internal abstract object? FromStoredValue(object value);

        //GetColumnType and PrepareParameter, for a caller that does not know the two types.
        internal abstract string? ColumnTypeOf(ColumnDescriptor column);

        internal abstract void Prepare(DbParameter parameter, ColumnDescriptor column);
    }

    /// <summary>
    ///     A handler of <typeparamref name="T"/> properties, stored as <typeparamref name="TStored"/>.
    /// </summary>
    /// <typeparam name="T">The type of the property. A <see cref="Nullable{T}"/> property uses the handler of the type it wraps.</typeparam>
    /// <typeparam name="TStored">
    ///     The type the database sees. One the provider declares no column for needs
    ///     <see cref="GetColumnType"/> or a <c>TypeName</c> for the table to be created, and may need
    ///     <see cref="PrepareParameter"/> or <see cref="Read"/>.
    /// </typeparam>
    /// <remarks>
    ///     A null property is written as SQL NULL and a NULL column reads back as null, without either
    ///     method being called. One instance serves every connection of its database, so it must be safe
    ///     to call from several threads. What it throws reaches the caller as it is.
    /// </remarks>
    public abstract class TypeHandler<T, TStored> : TypeHandler, IStoredValueReader<T>
    {
        /// <inheritdoc/>
        public sealed override Type ClrType => typeof(T);

        /// <inheritdoc/>
        public sealed override Type StoredType => typeof(TStored);

        /// <summary>The value to write for <paramref name="value"/>. Returning null writes NULL.</summary>
        public abstract TStored ToStored(T value);

        /// <summary>The property value for what the column holds.</summary>
        public abstract T FromStored(TStored value);

        /// <summary>
        ///     The column type <c>CREATE TABLE</c> declares, or <c>null</c> for the provider's type of
        ///     <typeparamref name="TStored"/>. A <c>TypeName</c> on the property wins; a <c>DEFAULT</c>
        ///     is appended as for any column. What is returned also counts as the declared type where a
        ///     parameter's declaration depends on it.
        /// </summary>
        /// <param name="column">The column being declared, with its attribute.</param>
        public virtual string? GetColumnType(ColumnDescriptor column) => null;

        /// <summary>
        ///     Adjusts a parameter of a handled column, after the provider has prepared it: the value
        ///     is already converted, or <see cref="DBNull"/>. Does nothing unless overridden. Bulk
        ///     inserts do not call it.
        /// </summary>
        /// <param name="parameter">The provider's parameter.</param>
        /// <param name="column">The column the parameter is bound for.</param>
        public virtual void PrepareParameter(DbParameter parameter, ColumnDescriptor column)
        {
        }

        /// <summary>
        ///     The property value of a column of the current row. Unless overridden, reads
        ///     <typeparamref name="TStored"/> as a required column of that type is read and calls
        ///     <see cref="FromStored"/>. A NULL in an optional column never reaches it. An identity
        ///     handed back by an insert goes to <see cref="FromStored"/> directly.
        /// </summary>
        /// <param name="reader">The reader, on the row to read.</param>
        /// <param name="ordinal">The ordinal of the column.</param>
        public virtual T Read(DbDataReader reader, int ordinal) => FromStored(RuntimeRowReader.StoredValue<TStored>.Read(reader, ordinal));

        internal sealed override object? ToStoredValue(object value) => ToStored((T)value);

        internal sealed override object? FromStoredValue(object value) => FromStored(IdentityConversion.To<TStored>(value)!);

        internal sealed override string? ColumnTypeOf(ColumnDescriptor column) => GetColumnType(column);

        internal sealed override void Prepare(DbParameter parameter, ColumnDescriptor column) => PrepareParameter(parameter, column);
    }
}
