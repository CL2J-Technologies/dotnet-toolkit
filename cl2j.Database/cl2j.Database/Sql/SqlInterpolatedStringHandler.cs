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
    ///     A hole is always a value, never text: no hole splices SQL. Doubled braces (<c>{{</c>,
    ///     <c>}}</c>) reach the text as one brace, as in any interpolated string. A format specifier or
    ///     an alignment on a hole is refused with <see cref="ArgumentException"/>: the server receives
    ///     the value, not its text, so either would be ignored. A collection is refused too, except a
    ///     <see cref="string"/> and a <c>byte[]</c>, which are one value each: a list of keys is read
    ///     with <c>Table&lt;T&gt;().QueryKeys</c>.
    /// </remarks>
    [InterpolatedStringHandler]
    public ref struct SqlInterpolatedStringHandler
    {
        //The text before the first hole, then the text after each hole: one more than the values.
        private readonly List<string> segments;
        private readonly List<object?> values;

        /// <summary>Called by the compiler with the length of the text and the number of holes.</summary>
        public SqlInterpolatedStringHandler(int literalLength, int formattedCount)
        {
            segments = new List<string>(formattedCount + 1) { string.Empty };
            values = new List<object?>(formattedCount);
        }

        /// <summary>Called by the compiler with the text between two holes, kept as it is.</summary>
        public readonly void AppendLiteral(string value) => segments[^1] += value;

        /// <summary>Called by the compiler with the value of a hole, kept to be sent as a parameter.</summary>
        /// <exception cref="ArgumentException">The value is a collection other than a string or a <c>byte[]</c>.</exception>
        public readonly void AppendFormatted<T>(T value) => Add(value);

        /// <summary>Called by the compiler for a hole whose value has no type of its own, such as <c>null</c>.</summary>
        /// <exception cref="ArgumentException">The value is a collection other than a string or a <c>byte[]</c>.</exception>
        public readonly void AppendFormatted(object? value) => Add(value);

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

        private readonly void Add(object? value)
        {
            if (value is IEnumerable and not string and not byte[])
                throw new ArgumentException($"A hole of Sql(...) is one value, sent as one parameter: a collection ('{value.GetType().Name}') cannot be one. To read the rows of a list of keys, use Table<T>().QueryKeys.", nameof(value));

            values.Add(value);
            segments.Add(string.Empty);
        }

        private static ArgumentException Ignored(string what)
            => new($"A hole of Sql(...) is sent as a parameter, whose value the server receives as it is: {what} would be ignored. Format the value in code before the hole, or remove it.");
    }
}
