using System.Runtime.CompilerServices;

namespace cl2j.Database.Databases
{
    /// <summary>
    ///     The text of a trace line written as an interpolated string, which nothing builds when the
    ///     logger does not take the trace level of the options.
    /// </summary>
    [InterpolatedStringHandler]
    internal ref struct TraceText
    {
        private DefaultInterpolatedStringHandler text;

        public TraceText(int literalLength, int formattedCount, OperationContext context, out bool enabled)
        {
            enabled = context.Logger.IsEnabled(context.Options.TraceLevel);
            Enabled = enabled;
            text = enabled ? new DefaultInterpolatedStringHandler(literalLength, formattedCount) : default;
        }

        /// <summary>True when the logger takes the line, so that there is a text to write.</summary>
        public bool Enabled { get; }

        public void AppendLiteral(string value) => text.AppendLiteral(value);

        public void AppendFormatted<T>(T value) => text.AppendFormatted(value);

        public string ToStringAndClear() => text.ToStringAndClear();
    }
}
