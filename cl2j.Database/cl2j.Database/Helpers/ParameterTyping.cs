using System.Data;
using System.Text;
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
        ///     Returns <see cref="DbType.AnsiString"/> for a string of ASCII characters that is bound
        ///     to a key column not declared Unicode, or compared as a filter value with a column
        ///     declared <c>varchar</c>, <c>char</c> or <c>text</c>; <see cref="DbType.DateTime2"/> for
        ///     a <see cref="DateTime"/>; and <c>null</c> — meaning leave ADO.NET's inference alone —
        ///     for everything else.
        ///
        ///     <para>
        ///     A <c>varchar</c> parameter holds what the code page of the database does, not that of
        ///     the column it goes to, and which code page that is is not known here. Every code page
        ///     holds ASCII. So a string with any other character is never declared
        ///     <see cref="DbType.AnsiString"/>, for a key as for a filter: it stays <c>nvarchar</c>,
        ///     reaches the server whole, and is compared by converting the column, which may scan its
        ///     index.
        ///     </para>
        ///
        ///     <para>
        ///     A declared non-Unicode type counts for a filter only, where the gain is an index seek
        ///     and nothing is stored: a value written by an insert or an update to a column that is no
        ///     key stays <c>nvarchar</c>, and the server converts it itself. A declaration that names
        ///     its collation (<c>COLLATE</c>) keeps a column that is no key <c>nvarchar</c>.
        ///     </para>
        ///
        ///     <para>
        ///     Without a declared type, only a key is taken as non-Unicode: it is an identifier or a
        ///     natural code, not prose, and that is where the cost lands anyway — the whole of the
        ///     "fetch the row with id X" surface. Unicode stays the default everywhere else — the
        ///     free-text columns, a biography, a city, a title — which means forgetting to declare a
        ///     column costs speed, never correctness.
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

            //A string outside ASCII is left to nvarchar, whatever the column.
            if (value is not string text || !Ascii.IsValid(text))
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
