using System.Collections;
using System.Runtime.CompilerServices;

namespace cl2j.Database
{
    /// <summary>
    ///     Builds the statement of <c>Sql(...)</c> from an interpolated string: the text between the
    ///     holes is kept exactly as written, and the value of each hole is kept beside it, to be sent
    ///     as a parameter. The compiler calls it; application code does not need to.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///     A hole is always a value, never text: no hole splices SQL. Doubled braces (<c>{{</c>,
    ///     <c>}}</c>) reach the text as one brace, as in any interpolated string. A format specifier or
    ///     an alignment on a hole is refused with <see cref="ArgumentException"/>: the server receives
    ///     the value, not its text, so either would be ignored. A collection is refused too, except a
    ///     <see cref="string"/> and a <c>byte[]</c>, which are one value each: a list of keys is read
    ///     with <c>Table&lt;T&gt;().QueryKeys</c>.
    ///     </para>
    ///     <para>
    ///     A hole becomes a placeholder such as <c>@p0</c>, so the text beside it must not change
    ///     what it names. Text that starts right after a hole with a character that would continue a
    ///     parameter name on one provider or another (a letter, a digit, <c>_</c>, <c>$</c>,
    ///     <c>@</c>, <c>#</c>, <c>.</c>) is refused, and so are two holes side by side: add a space
    ///     or an operator between them. Never quote a hole: <c>'{x}'</c> is refused, the value being
    ///     already a parameter, which quoted would be the text of its placeholder. For <c>LIKE</c>,
    ///     put the <c>%</c> in the value: <c>LIKE {"%" + term + "%"}</c>. Each refusal is an
    ///     <see cref="ArgumentException"/> thrown as the string is built, before anything runs.
    ///     </para>
    ///     <para>
    ///     A null value is declared as a value of the static type of its hole would be
    ///     (<c>int? x = null</c> as an <c>int</c>), so that one text serves with and without a value.
    ///     </para>
    ///     <para>
    ///     A <see cref="string"/> hole is sent as <c>nvarchar</c> on SQL Server, which keeps a
    ///     <c>varchar</c> index from being seeked. To compare with a <c>varchar</c> column, make the
    ///     hole an <see cref="AnsiString"/>: <c>WHERE Code = {new AnsiString(code)}</c>.
    ///     </para>
    /// </remarks>
    [InterpolatedStringHandler]
    public ref struct SqlInterpolatedStringHandler
    {
        //The text before the first hole, then the text after each hole: one more than the values.
        private readonly List<string> segments;
        private readonly List<object?> values;

        //The static type of each hole, a Nullable<T> included: the type of the property it stands for.
        private readonly List<Type?> types;

        /// <summary>Called by the compiler with the length of the text and the number of holes.</summary>
        public SqlInterpolatedStringHandler(int literalLength, int formattedCount)
        {
            segments = new List<string>(formattedCount + 1) { string.Empty };
            values = new List<object?>(formattedCount);
            types = new List<Type?>(formattedCount);
        }

        /// <summary>Called by the compiler with the text between two holes, kept as it is.</summary>
        /// <exception cref="ArgumentException">
        ///     The text right after a hole would continue the name of its parameter, or closes a quote
        ///     the text right before it opened.
        /// </exception>
        public readonly void AppendLiteral(string value)
        {
            //Only the text right beside a hole is looked at: no quote is tracked across the text.
            if (values.Count > 0 && segments[^1].Length == 0 && value.Length > 0)
            {
                var hole = values.Count - 1;
                if (value[0] == '\'' && segments[^2].EndsWith('\''))
                    throw new ArgumentException($"The value of hole {hole} is already a parameter: enclosed in quotes, it would be the text of its placeholder, never the value, so drop the quotes. For LIKE, put the % in the value: LIKE {{\"%\" + term + \"%\"}}.", nameof(value));
                if (ContinuesName(value[0]))
                    throw new ArgumentException($"The text right after hole {hole} starts with '{value[0]}', which would continue the name of its parameter: add a space or an operator between them.", nameof(value));
            }

            segments[^1] += value;
        }

        /// <summary>Called by the compiler with the value of a hole, kept to be sent as a parameter.</summary>
        /// <exception cref="ArgumentException">
        ///     The value is a collection other than a string or a <c>byte[]</c>, or the hole comes
        ///     right after another.
        /// </exception>
        public readonly void AppendFormatted<T>(T value) => Add(value, typeof(T));

        /// <summary>Called by the compiler for a hole whose value has no type of its own, such as <c>null</c>.</summary>
        /// <exception cref="ArgumentException">
        ///     The value is a collection other than a string or a <c>byte[]</c>, or the hole comes
        ///     right after another.
        /// </exception>
        public readonly void AppendFormatted(object? value) => Add(value, null);

#pragma warning disable CA1822 // The compiler calls these on the handler it built; they cannot be static.

        /// <summary>Refuses a hole with a format specifier: the server receives the value, not its text.</summary>
        /// <exception cref="ArgumentException">Always.</exception>
        public readonly void AppendFormatted<T>(T value, string? format)
            => throw Ignored($"the format specifier ':{format}'");

        /// <summary>Refuses a hole with an alignment: the server receives the value, not its text.</summary>
        /// <exception cref="ArgumentException">Always.</exception>
        public readonly void AppendFormatted<T>(T value, int alignment)
            => throw Ignored($"the alignment ',{alignment}'");

        /// <summary>Refuses a hole with an alignment and a format specifier: the server receives the value, not its text.</summary>
        /// <exception cref="ArgumentException">Always.</exception>
        public readonly void AppendFormatted<T>(T value, int alignment, string? format)
            => throw Ignored($"the alignment ',{alignment}' and the format specifier ':{format}'");

#pragma warning restore CA1822

        /// <summary>The text around the holes; <c>null</c> for a handler no interpolated string built.</summary>
        internal readonly List<string>? Segments => segments;

        /// <summary>The value of each hole, in order.</summary>
        internal readonly List<object?> Values => values;

        /// <summary>The static type of each hole, in order, a <c>Nullable&lt;T&gt;</c> included; <c>null</c> for one that has none, such as <c>{null}</c>.</summary>
        internal readonly List<Type?> Types => types;

        private readonly void Add(object? value, Type? type)
        {
            if (values.Count > 0 && segments[^1].Length == 0)
                throw new ArgumentException($"The text right after hole {values.Count - 1} is hole {values.Count}: two placeholders side by side read as one name, so add a space or an operator between them.", nameof(value));

            if (value is IEnumerable and not string and not byte[])
                throw new ArgumentException($"A hole of Sql(...) is one value, sent as one parameter: a collection ('{value.GetType().Name}') cannot be one. To read the rows of a list of keys, use Table<T>().QueryKeys.", nameof(value));

            values.Add(value);
            types.Add(type);
            segments.Add(string.Empty);
        }

        //A character a provider reads as part of a parameter name: letters and digits everywhere, and
        //_ $ @ # . which one driver or another accepts.
        private static bool ContinuesName(char character)
            => char.IsLetterOrDigit(character) || character is '_' or '$' or '@' or '#' or '.';

        private static ArgumentException Ignored(string what)
            => new($"A hole of Sql(...) is sent as a parameter, whose value the server receives as it is: {what} would be ignored. Format the value in code before the hole, or remove it.");
    }
}
