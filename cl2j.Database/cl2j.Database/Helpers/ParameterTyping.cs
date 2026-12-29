using System.Data;
using cl2j.Database.Descriptors;

namespace cl2j.Database.Helpers
{
    /// <summary>
    ///     Decides whether a parameter needs a <see cref="DbType"/> of our own, rather than the one
    ///     ADO.NET infers from the CLR type.
    ///
    ///     <para>
    ///     There are two such cases; the second, <see cref="DateTime"/> bound as <c>datetime2</c>, is
    ///     explained where it is decided. First: a .NET <c>string</c> infers as <c>nvarchar</c>. Compared against
    ///     a <c>varchar</c> column, SQL Server's data-type precedence puts <c>nvarchar</c> higher
    ///     and converts <b>the column</b> rather than the parameter — and a converted column cannot
    ///     be seeked. The index is still there; the query simply stops using it and scans instead,
    ///     so the cost grows with the table. The plan shows the conversion as <c>CONVERT_IMPLICIT</c>
    ///     on the column, which <c>ParameterTypingPlanTests</c> checks; the cost itself is not
    ///     measured here.
    ///     </para>
    ///
    ///     <para>
    ///     Nothing fails. No exception, no plan warning, and the answer is byte-for-byte correct.
    ///     The only symptom is an application that gets slower as its tables grow, which reads as
    ///     "we need more hardware" rather than as a defect.
    ///     </para>
    /// </summary>
    internal static class ParameterTyping
    {
        /// <summary>
        ///     Returns <see cref="DbType.AnsiString"/> for a string bound to a key column that is not
        ///     declared Unicode, and for a filter value compared with a column declared
        ///     <c>varchar</c>, <c>char</c> or <c>text</c>; <see cref="DbType.DateTime2"/> for a
        ///     <see cref="DateTime"/>; and <c>null</c> — meaning leave ADO.NET's inference alone —
        ///     for everything else.
        ///
        ///     <para>
        ///     <b>The narrowness is the point, and it is not a matter of taste.</b> Free-text
        ///     columns — a biography, a city, a title — are genuinely <c>nvarchar</c> and must stay
        ///     that way. Binding one as <see cref="DbType.AnsiString"/> silently drops every
        ///     non-ASCII character on write: an accent, an emoji, a name in Cyrillic, gone, with no
        ///     error. That is data loss, which is strictly worse than a slow query.
        ///     </para>
        ///
        ///     <para>
        ///     A <c>varchar</c> parameter is encoded in the code page of the database, not of the
        ///     column it goes to. A column may be declared <c>varchar</c> here and have another
        ///     collation on the server, a UTF-8 one for instance, which holds what that code page
        ///     does not. So a declared non-Unicode type counts for a filter only, where the gain is an
        ///     index seek and nothing is stored: a value written by an insert or an update to a column
        ///     that is no key stays <c>nvarchar</c>, and the server converts it itself.
        ///     </para>
        ///
        ///     <para>
        ///     What is left: a filter value the code page of the database does not hold can miss rows
        ///     on a column collated otherwise, as a key already can. A declaration that names its
        ///     collation (<c>COLLATE</c>) keeps a column that is no key <c>nvarchar</c>.
        ///     </para>
        ///
        ///     <para>
        ///     Without a declared type, only a key is taken as non-Unicode: it is an identifier or a
        ///     natural code, not prose, and that is where the cost lands anyway — the whole of the
        ///     "fetch the row with id X" surface. Unicode stays the default everywhere else, which
        ///     means forgetting to declare a column costs speed, never correctness.
        ///     </para>
        /// </summary>
        /// <param name="column">The column the value is bound as, when there is one.</param>
        /// <param name="value">The value bound.</param>
        /// <param name="filter">True when the value is compared with the column and is not written to it.</param>
        internal static DbType? DbTypeFor(ColumnDescriptor? column, object? value, bool filter = false)
        {
            //A DateTime infers as datetime: 1753 onwards, rounded to 1/300 of a second. The column
            //this library creates for it is datetime2, which holds year 1 and 100 ns, so the
            //parameter has to be as wide as the column or DateTime.MinValue throws and a value with
            //a tick in it is rounded on the way in. A column declared another type, by TypeName or
            //by its handler, is left alone.
            if (value is DateTime)
                return DeclaredOtherThanDateTime2(column?.DeclaredType) ? null : DbType.DateTime2;

            if (value is not string)
                return null;

            //No column means nothing tells us the value is an identifier rather than prose.
            if (column is null)
                return null;

            var declared = column.DeclaredType;
            if (filter && DeclaredNonUnicode(declared))
                return DbType.AnsiString;

            //The same binding runs on INSERT and UPDATE, not only on reads, so a key column that
            //is genuinely Unicode would lose its non-ASCII characters on write. The declared
            //column type is where a schema says so, and it wins over the default.
            if (!column.IsKey || DeclaredUnicode(declared))
                return null;

            return DbType.AnsiString;
        }

        //A string key is bound as AnsiString, which holds only what the code page of the server does:
        //compared by that parameter alone, a value can meet the row of another key.
        internal static bool LosesCharacters(ColumnDescriptor column)
            => (column.TypeHandler?.StoredType ?? column.Property.PropertyType) == typeof(string)
                && DbTypeFor(column, string.Empty) == DbType.AnsiString;

        /// <summary>
        ///     True when a declared column type is <c>varchar</c>, <c>char</c> or <c>text</c>, sized
        ///     or not, with no collation of its own. The whole name must match: <c>nvarchar</c>,
        ///     <c>ntext</c> and <c>citext</c> are other types.
        /// </summary>
        private static bool DeclaredNonUnicode(string? typeName)
        {
            if (string.IsNullOrWhiteSpace(typeName) || typeName.Contains("COLLATE", StringComparison.OrdinalIgnoreCase))
                return false;

            var trimmed = typeName.AsSpan().Trim();
            var end = trimmed.IndexOfAny('(', ' ');
            var name = end < 0 ? trimmed : trimmed[..end];

            return name.Equals("varchar", StringComparison.OrdinalIgnoreCase)
                || name.Equals("char", StringComparison.OrdinalIgnoreCase)
                || name.Equals("text", StringComparison.OrdinalIgnoreCase);
        }

        private static bool DeclaredOtherThanDateTime2(string? typeName)
            => !string.IsNullOrWhiteSpace(typeName) && !typeName.TrimStart().StartsWith("datetime2", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        ///     True when a declared column type is one of the Unicode ones. Matches on the prefix
        ///     so that <c>nvarchar</c>, <c>nvarchar(100)</c>, <c>nchar(2)</c> and <c>ntext</c> all
        ///     read the same. Anything the schema does not declare falls through to the default.
        /// </summary>
        private static bool DeclaredUnicode(string? typeName)
        {
            if (string.IsNullOrWhiteSpace(typeName))
                return false;

            var trimmed = typeName.TrimStart();

            return trimmed.StartsWith("nvarchar", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("nchar", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("ntext", StringComparison.OrdinalIgnoreCase);
        }
    }
}
