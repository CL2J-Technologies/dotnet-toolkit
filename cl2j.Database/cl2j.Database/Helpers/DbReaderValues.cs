using System.ComponentModel;
using System.Data.Common;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using cl2j.Database.TypeHandlers;

namespace cl2j.Database.Helpers
{
    /// <summary>
    ///     The conversions a row reader applies to what a provider hands back, shared by the reader the
    ///     source generator writes and the one built at run time, so the two cannot disagree.
    ///
    ///     <para>
    ///     The reader is cached per entity type, not per provider, so these read every provider's shapes.
    ///     SqlClient returns a <c>date</c> as a <see cref="DateTime"/>, a <c>time</c> as a
    ///     <see cref="TimeSpan"/> and a <c>char(1)</c> as a <see cref="string"/> (issue #46). Npgsql
    ///     returns a <see cref="short"/> for a <see cref="byte"/> property, PostgreSQL having no one-byte
    ///     integer, and a <see cref="DateOnly"/> for a <c>date</c> column read into a
    ///     <see cref="DateTime"/> property (issue #167). Npgsql (<c>timestamptz</c>) and MySqlConnector (<c>datetime</c> has no offset) return
    ///     a <see cref="DateTime"/> for a <see cref="DateTimeOffset"/> property. MySQL stores a
    ///     <see cref="float"/> in a double column, so a double is accepted for a float property. A value
    ///     that already has the property's type is passed through.
    ///     </para>
    ///
    ///     <para>
    ///     Public because generated code calls it; not meant to be called directly.
    ///     </para>
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class DbReaderValues
    {
        /// <summary>A <see cref="DateTime"/> (SqlClient <c>date</c>) is read as its date.</summary>
        public static DateOnly ToDateOnly(object value) => value switch
        {
            DateTime d => DateOnly.FromDateTime(d),
            _ => (DateOnly)value
        };

        /// <summary>
        ///     A <see cref="DateTime"/> is passed through. A <see cref="DateOnly"/> (Npgsql hands one back
        ///     for a <c>date</c> column from <see cref="DbDataReader.GetValue"/>) is read as the first
        ///     instant of that day, the <see cref="DateTime"/> of <see cref="DateTimeKind.Unspecified"/>
        ///     kind that <see cref="DbDataReader.GetDateTime"/> gives for the same column.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static DateTime ToDateTime(object value)
            => value is DateTime d ? d : DateTimeNotHandedBack(value);

        //Apart from ToDateTime, which stays the type test and unboxing a cast is. Anything but a date
        //fails as that cast does.
        private static DateTime DateTimeNotHandedBack(object value)
            => value is DateOnly date ? date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified) : (DateTime)value;

        /// <summary>A <see cref="TimeSpan"/> (SqlClient <c>time</c>) is read as a time of day.</summary>
        public static TimeOnly ToTimeOnly(object value) => value switch
        {
            TimeSpan t => TimeOnly.FromTimeSpan(t),
            _ => (TimeOnly)value
        };

        /// <summary>A <see cref="string"/> (a <c>char(1)</c> column) is read as its first character, an empty one as <c>'\0'</c>.</summary>
        public static char ToChar(object value) => value switch
        {
            string s => s.Length == 0 ? '\0' : s[0],
            _ => (char)value
        };

        /// <summary>Any integer (Npgsql hands back a <see cref="short"/>) is read as a byte; one that does not fit throws rather than truncating.</summary>
        public static byte ToByte(object value) => value switch
        {
            byte b => b,
            _ => Convert.ToByte(value, CultureInfo.InvariantCulture)
        };

        /// <summary>A <see cref="double"/> (MySQL stores a float in a double column) is read as a float.</summary>
        public static float ToSingle(object value) => value switch
        {
            float f => f,
            _ => Convert.ToSingle(value, CultureInfo.InvariantCulture)
        };

        /// <summary>
        ///     A <see cref="Guid"/> is passed through. Bytes (MySqlConnector 3 hands them back for a
        ///     <c>varbinary(16)</c> under <c>GuidFormat=Binary16</c>) are read again through
        ///     <see cref="DbDataReader.GetGuid"/>: their order depends on the connection, which only the
        ///     driver knows.
        /// </summary>
        /// <param name="value">What <see cref="DbDataReader.GetValue"/> returned for the column.</param>
        /// <param name="reader">The reader the value came from, positioned on the same row.</param>
        /// <param name="ordinal">The column the value came from.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Guid ToGuid(object value, DbDataReader reader, int ordinal)
            => value is Guid g ? g : GuidNotHandedBack(value, reader, ordinal);

        //Apart from ToGuid, which stays the type test and unboxing a cast is. Anything but bytes fails
        //as that cast does.
        private static Guid GuidNotHandedBack(object value, DbDataReader reader, int ordinal)
            => value is byte[] ? reader.GetGuid(ordinal) : (Guid)value;

        /// <summary>
        ///     A <see cref="DateTime"/> is read as the UTC instant, which is how Npgsql and MySqlConnector
        ///     write a <see cref="DateTimeOffset"/> parameter: Unspecified and Utc kinds are taken as UTC,
        ///     a Local kind is converted with <c>ToUniversalTime()</c>.
        /// </summary>
        public static DateTimeOffset ToDateTimeOffset(object value) => value switch
        {
            DateTime m => new DateTimeOffset(m.Kind == DateTimeKind.Local ? m.ToUniversalTime() : DateTime.SpecifyKind(m, DateTimeKind.Utc)),
            _ => (DateTimeOffset)value
        };

        /// <summary>
        ///     A JSON column: SQL NULL reads as the default. A bulk insert writes NULL for a null property,
        ///     where Insert writes the text <c>null</c>; both read back as null.
        /// </summary>
        public static T? Json<T>(DbDataReader reader, int ordinal)
            => reader.IsDBNull(ordinal) ? default : JsonSerializer.Deserialize<T>(reader.GetString(ordinal));

        /// <summary>
        ///     A column whose type may have a handler. With one, the stored value is read as a property
        ///     of the stored type would be, then handed to it. Without one, the value is cast.
        /// </summary>
        /// <param name="reader">A reader positioned on a row.</param>
        /// <param name="ordinal">The column to read.</param>
        /// <param name="handler">The handler of the column, or null.</param>
        /// <param name="strict">A key or required column: a NULL is not tested for, and fails as the
        ///     provider fails it. Otherwise a NULL reads as the default, without reaching the handler.</param>
        public static T Handled<T>(DbDataReader reader, int ordinal, object? handler, bool strict)
        {
            ArgumentNullException.ThrowIfNull(reader);

            if (handler is IStoredValueReader<T> stored)
                return !strict && reader.IsDBNull(ordinal) ? default! : stored.Read(reader, ordinal);

            var value = reader.GetValue(ordinal);
            return !strict && value is DBNull ? default! : (T)value;
        }

        /// <summary><see cref="Handled{T}"/> for a <see cref="Nullable{T}"/> property, whose handler serves the wrapped type.</summary>
        /// <inheritdoc cref="Handled{T}"/>
        public static T? HandledNullable<T>(DbDataReader reader, int ordinal, object? handler, bool strict)
            where T : struct
        {
            ArgumentNullException.ThrowIfNull(reader);

            if (handler is IStoredValueReader<T> stored)
                return !strict && reader.IsDBNull(ordinal) ? null : stored.Read(reader, ordinal);

            var value = reader.GetValue(ordinal);
            return !strict && value is DBNull ? null : (T?)value;
        }
    }
}
