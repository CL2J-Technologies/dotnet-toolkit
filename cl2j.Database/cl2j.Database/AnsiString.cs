namespace cl2j.Database
{
    /// <summary>
    ///     A string sent to the server as an ANSI one (<c>varchar</c> on SQL Server), in a parameter
    ///     of raw SQL: a property of the anonymous object of <c>Query</c>, <c>QuerySingle</c>,
    ///     <c>QueryStream</c> and <c>Execute</c>, or a hole of <c>Sql(...)</c>.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///     <b>Why it exists.</b> A plain <see cref="string"/> is sent as <c>nvarchar</c>. Compared with
    ///     a <c>varchar</c> column, SQL Server converts <b>the column</b> to <c>nvarchar</c> (its data
    ///     type precedence puts <c>nvarchar</c> higher), and a converted column cannot be seeked: the
    ///     index is still there and the query scans it instead. Nothing fails and the answer is
    ///     correct; the query only gets slower as the table grows. An <see cref="AnsiString"/>
    ///     sends <c>varchar</c>, so the index is seeked. The library already does this for the string
    ///     keys of an entity; raw SQL has no column to read it from, so the caller says it.
    ///     </para>
    ///     <para>
    ///     <b>Why there is no implicit conversion from <see cref="string"/>.</b> An implicit
    ///     conversion would make every string ANSI by accident, and an ANSI parameter drops every
    ///     character its code page does not hold, an accent or an emoji included, without an error.
    ///     That is data loss on a write to an <c>nvarchar</c> column, so each use is written out:
    ///     <c>new { Code = new AnsiString(code) }</c>. For the same reason there is no option that
    ///     makes every string ANSI. Use it for an identifier or a code that is compared with a
    ///     <c>varchar</c> column, never for text a person wrote.
    ///     </para>
    ///     <para>
    ///     <b>Size.</b> The parameter is declared <paramref name="Length"/> characters long when one is
    ///     given, else 8000, the longest <c>varchar</c> that is not <c>max</c>, and <c>max</c> (-1) for
    ///     a longer value, so the declaration does not change with the value and a plan is reused. A
    ///     <paramref name="Length"/> shorter than the value is refused with
    ///     <see cref="ArgumentException"/> when the parameter is bound: the value is never cut
    ///     silently. A <paramref name="Length"/> of -1 declares <c>max</c>. A <paramref name="Length"/>
    ///     above 8000 is handed to the provider as it is, and the value is written whole.
    ///     </para>
    ///     <para>
    ///     A <c>null</c> <paramref name="Value"/>, like an <c>AnsiString?</c> that is <c>null</c>, is sent as
    ///     a database null declared as an ANSI string. PostgreSQL and MySQL have no ANSI string
    ///     parameter of their own: it is sent as text there, which changes nothing for the value.
    ///     </para>
    /// </remarks>
    /// <param name="Value">The text to send; <c>null</c> is sent as a database null.</param>
    /// <param name="Length">The declared length of the parameter, in characters; <c>null</c> for the
    ///     default size, -1 for <c>max</c>.</param>
    public readonly record struct AnsiString(string? Value, int? Length = null);
}
