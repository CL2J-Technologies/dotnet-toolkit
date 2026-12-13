using System.Globalization;
using cl2j.Database.Descriptors;

namespace cl2j.Database.Helpers
{
    /// <summary>
    ///     What a bulk insert writes for the properties of an item. One rule for the rows of
    ///     <see cref="DataTableHelpers"/> and of the reader a provider is handed.
    /// </summary>
    internal static class StoredValues
    {
        /// <summary>
        ///     The value to write for a column of an item: the JSON text, what the type handler
        ///     stores, or the property value, and <see cref="DBNull"/> for none. It is not yet of the
        ///     type of the column, see <see cref="As"/>.
        /// </summary>
        public static object Of(object? item, ColumnDescriptor column)
        {
            var v = column.Property.GetValue(item);
            //The same rule as Insert: a null DateTimeOffset with no column default becomes the
            //current time, and a value is kept. This branch used to replace every value of a
            //DateTimeOffset property by UtcNow, whatever the caller had set, offset included.
            if (v is null)
                return column.Property.PropertyType == Types.TypeDateTimeOffset && string.IsNullOrEmpty(column.Default) ? DateTimeOffset.UtcNow : DBNull.Value;
            if (column.Json)
                return ConnectionExtensions.ToJsonString(v);
            if (column.TypeHandler is { } handler)
                return handler.ToStoredValue(v) ?? DBNull.Value;

            return v;
        }

        /// <summary>
        ///     The type of the values of a column: <c>string</c> for a JSON one, else the stored type
        ///     without its <see cref="Nullable{T}"/>, and for an enum the integer it is stored as.
        /// </summary>
        public static Type TypeOf(ColumnDescriptor column)
        {
            if (column.Json)
                return Types.TypeString;

            var type = Nullable.GetUnderlyingType(column.StoredType) ?? column.StoredType;
            return type.IsEnum ? Enum.GetUnderlyingType(type) : type;
        }

        /// <summary>
        ///     A value as a <see cref="System.Data.DataColumn"/> of <paramref name="type"/> would have
        ///     kept it, which is what providers have always been given.
        /// </summary>
        public static object As(object value, Type type)
        {
            //A DataColumn keeps no kind on a date, and a provider may refuse a UTC one.
            if (value is DateTime moment && type == Types.TypeDateTime)
                return DateTime.SpecifyKind(moment, DateTimeKind.Unspecified);

            return value is DBNull || type.IsInstanceOfType(value) ? value : Convert.ChangeType(value, type, CultureInfo.CurrentCulture);
        }
    }
}
