using System.Data;
using System.Data.Common;
using System.Globalization;
using cl2j.Database.Descriptors;

namespace cl2j.Database.Helpers
{
    /// <summary>
    ///     Builds every parameter the library sends, and declares it by its type rather than by its
    ///     value.
    ///
    ///     <para>
    ///     Left to itself, SqlClient sizes a parameter from the value it holds: <c>nvarchar(3)</c>
    ///     for "abc", <c>nvarchar(10)</c> for a ten-character string, <c>decimal(3,1)</c> for 45.5,
    ///     <c>decimal(14,12)</c> for 45.123456789012, and <c>nvarchar(4000)</c> for a null whatever
    ///     the column. The declarations are part of the batch text SQL Server caches plans by, so
    ///     every new length, scale or null is a new text: one more compilation, one more plan in
    ///     the cache. Measured on a recommendation query: 79 compilations for 206 executions, about
    ///     72 ms of CPU each time, and 25,000 cached plans after two passes over 400 users.
    ///     </para>
    ///
    ///     <para>
    ///     Nothing here may change a value. A declaration smaller than the value is not an error to
    ///     SqlClient: it sends the first <c>Size</c> characters, or rounds to the declared scale,
    ///     and says nothing. Each rule therefore widens past what it fixes, or steps aside.
    ///     </para>
    /// </summary>
    internal static class ParameterDeclaration
    {
        /// <summary>The longest <c>nvarchar</c> that is not <c>max</c>.</summary>
        internal const int UnicodeSize = 4000;

        /// <summary>The longest <c>varchar</c> that is not <c>max</c>.</summary>
        internal const int AnsiSize = 8000;

        /// <summary><c>decimal(38,18)</c>, used for the values that fit it safely: ten digits before the point, eighteen after.</summary>
        internal const byte DecimalPrecision = 38;

        internal const byte DecimalScale = 18;

        //The smallest magnitude that is no longer declared decimal(38,18): 10^10. The server type
        //holds up to 10^20, but SqlClient scales the value to the declared scale in a System.Decimal,
        //whose 96-bit mantissa stops at 28 digits. Ten before the point and eighteen after is the
        //most that survives: from eleven digits the insert threw OverflowException.
        private const decimal DecimalLimit = 10_000_000_000m;

        /// <summary>
        ///     Creates the parameter, gives it its value, type and declaration, and adds it to the
        ///     command.
        /// </summary>
        /// <param name="command">The command the parameter is added to.</param>
        /// <param name="name">The parameter name.</param>
        /// <param name="column">The property the value came from, when there is one. Its type is
        ///     what declares a null.</param>
        /// <param name="value">The value to send; null is sent as a database null. An
        ///     <see cref="AnsiString"/> is sent as its text, declared <see cref="DbType.AnsiString"/>.</param>
        /// <param name="dbType">A type the caller insists on. Without one, <see cref="ParameterTyping"/>
        ///     decides, and a null takes the type of its property.</param>
        /// <param name="valueType">The type of a value that comes from no property, such as the
        ///     static type of a hole of <c>Sql(...)</c>: a null of it takes that type. Ignored when
        ///     there is a column.</param>
        /// <param name="filter">True when the value is compared with its column and is not written to it.</param>
        internal static DbParameter Bind(DbCommand command, string name, ColumnDescriptor? column, object? value, DbType? dbType = null, Type? valueType = null, bool filter = false)
        {
            //An AnsiString says what the caller wants sent: its text, declared as an ANSI string.
            var ansi = AnsiOf(value, column?.Property.PropertyType ?? valueType);
            if (ansi is { } declared)
            {
                value = declared.Value;
                dbType = DbType.AnsiString;
            }

            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            //An enum is sent as its Int32 value, which is how its column is declared (int / integer).
            //Npgsql refuses a CLR enum parameter unless it is given a PostgreSQL enum type name, and
            //SqlClient already infers an enum as Int32, so nothing changes there.
            var isEnum = value is Enum;
            parameter.Value = isEnum ? Convert.ToInt32(value, CultureInfo.InvariantCulture) : value ?? DBNull.Value;

            //The stored type: a handled property is declared as what its handler turns it into.
            //An AnsiString is declared as the string it holds, null included.
            var declaredType = ansi is not null ? typeof(string) : column is null ? valueType : Nullable.GetUnderlyingType(column.StoredType) ?? column.StoredType;

            var type = dbType ?? (isEnum ? (DbType?)DbType.Int32 : null) ?? ParameterTyping.DbTypeFor(column, value, filter) ?? (value is null ? NullType(command, column, declaredType, filter) : null);
            if (type is not null)
                parameter.DbType = type.Value;

            Declare(parameter, value, declaredType);
            if (ansi?.Length is { } length)
                parameter.Size = AnsiLength(name, length, value as string);

            command.Parameters.Add(parameter);
            return parameter;
        }

        /// <summary>
        ///     The <see cref="AnsiString"/> a value is, or a null is of: an <c>AnsiString?</c> that is
        ///     null is the null of an ANSI string, whatever the column says of its property.
        /// </summary>
        private static AnsiString? AnsiOf(object? value, Type? declaredType)
        {
            if (value is AnsiString ansi)
                return ansi;

            return value is null && declaredType is not null && (Nullable.GetUnderlyingType(declaredType) ?? declaredType) == typeof(AnsiString)
                ? default(AnsiString)
                : null;
        }

        /// <summary>
        ///     The size an <see cref="AnsiString"/> declares: its <c>Length</c>, which must hold the
        ///     value. A declaration smaller than the value is not an error to SqlClient, which sends
        ///     the first <c>Size</c> characters and says nothing, so it is refused here.
        /// </summary>
        private static int AnsiLength(string name, int length, string? text)
        {
            if (length != -1 && length < 1)
                throw new ArgumentException($"The Length of the AnsiString of parameter '{name}' is {length}: a length is a number of characters, at least 1, or -1 for max.", nameof(length));

            if (length != -1 && text is not null && text.Length > length)
                throw new ArgumentException($"The AnsiString of parameter '{name}' is {text.Length} characters long and its Length is {length}: the value would be cut. Give a Length of at least {text.Length}, -1 for max, or none for the default size.", nameof(length));

            return length;
        }

        /// <summary>
        ///     The type a null is declared with: the one a value of the same property would get, so
        ///     that a query run with and without a value is one text rather than two. Null when the
        ///     property says nothing useful, which leaves the provider's default in place.
        /// </summary>
        private static DbType? NullType(DbCommand command, ColumnDescriptor? column, Type? declaredType, bool filter)
        {
            if (declaredType is null)
                return null;

            if (declaredType == typeof(DateTime))
                return ParameterTyping.DbTypeFor(column, default(DateTime)) ?? DbType.DateTime;

            //The key rule reads the value, and a null has none: ask it about an empty string of the
            //same column, which is what a value of that property would be.
            if (declaredType == typeof(string))
                return ParameterTyping.DbTypeFor(column, string.Empty, filter) ?? DbType.String;

            if (declaredType == typeof(byte[]))
                return DbType.Binary;

            //Declared Int32, like a value of the property is (see Bind): Npgsql cannot infer a type
            //from a CLR enum.
            if (declaredType.IsEnum)
                return DbType.Int32;

            if (!declaredType.IsValueType)
                return null;

            //Inferred by the provider itself from a default value of the type, rather than from a
            //table of our own: the declaration a value gets is exactly the provider's inference, and
            //a table could only ever drift from it.
            var probe = command.CreateParameter();
            try
            {
                probe.Value = Activator.CreateInstance(declaredType)!;
                return probe.DbType;
            }
            catch (ArgumentException) when (column is null || column.TypeHandler is not null)
            {
                //A stored type the provider infers nothing from, as SqlClient says by throwing. The
                //parameter keeps the provider's default, and the handler may still declare it. A value
                //with no column (a hole of Sql(...)) of a type no provider knows keeps it too.
                return null;
            }
        }

        private static void Declare(DbParameter parameter, object? value, Type? declaredType)
        {
            if (value is string || (value is null && declaredType == typeof(string)))
            {
                var size = parameter.DbType == DbType.AnsiString ? AnsiSize : UnicodeSize;
                parameter.Size = value is string text && text.Length > size ? -1 : size;
            }
            else if (value is decimal number ? Fits(number) : value is null && declaredType == typeof(decimal))
            {
                parameter.Precision = DecimalPrecision;
                parameter.Scale = DecimalScale;
            }
        }

        //decimal(38,18) would round the nineteenth decimal and overflow from 10^10. Such a value keeps
        //the provider's own declaration: a plan of its own is a fair price for keeping every digit.
        private static bool Fits(decimal number) => number.Scale <= DecimalScale && Math.Abs(number) < DecimalLimit;
    }
}
