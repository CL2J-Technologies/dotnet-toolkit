using System.Data.Common;
using cl2j.Database.Helpers;

namespace cl2j.Database.TypeHandlers
{
    /// <summary>
    ///     Converts a type of your own to and from a <em>stored type</em> the library already maps, so
    ///     that a column can be declared, bound, bulk inserted and read for a type no provider knows.
    ///     Derive from <see cref="TypeHandler{T, TStored}"/> and register it on a database with
    ///     <c>AddTypeHandler</c>.
    /// </summary>
    public abstract class TypeHandler
    {
        private protected TypeHandler()
        {
        }

        /// <summary>The type of the property this handler serves. The match is exact.</summary>
        public abstract Type ClrType { get; }

        /// <summary>The type the database sees: a built-in mapped type, or an enum.</summary>
        public abstract Type StoredType { get; }

        //ToStored, for a value known only as an object. It must be an instance of ClrType.
        internal abstract object? ToStoredValue(object value);

        //FromStored, for what a server or an identifier generator hands over: converted to the stored
        //type first, since an identity comes back in the server's own type.
        internal abstract object? FromStoredValue(object value);
    }

    /// <summary>
    ///     A handler of <typeparamref name="T"/> properties, stored as <typeparamref name="TStored"/>.
    /// </summary>
    /// <typeparam name="T">The type of the property. A <see cref="Nullable{T}"/> property uses the handler of the type it wraps.</typeparam>
    /// <typeparam name="TStored">A type the library maps to a column, or an enum.</typeparam>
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

        internal sealed override object? ToStoredValue(object value) => ToStored((T)value);

        internal sealed override object? FromStoredValue(object value) => FromStored(IdentityConversion.To<TStored>(value)!);

        T IStoredValueReader<T>.ReadStored(DbDataReader reader, int ordinal) => FromStored(RuntimeRowReader.StoredValue<TStored>.Read(reader, ordinal));
    }
}
