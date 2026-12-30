using System.Data.Common;

namespace cl2j.Database.Helpers
{
    /// <summary>
    ///     Turns the current row of a <see cref="DbDataReader"/> into a <typeparamref name="T"/>. Get one
    ///     with <see cref="DbReaderExtensions.GetRowReader{T}(Descriptors.TableDescriptor)"/>; it is
    ///     cached per type and safe to share between threads.
    ///
    ///     <para>
    ///     Columns are matched by name, whatever their position. Resolve the ordinals once per result set with
    ///     <see cref="GetOrdinals"/>, then call <see cref="Read"/> for each row the reader is positioned
    ///     on. A column the type maps but the result set lacks fails in <see cref="GetOrdinals"/>, with
    ///     the provider's exception naming the column.
    ///     </para>
    /// </summary>
    public sealed class DbRowReader<T>
    {
        private readonly string[] columnNames;

        //A provider may match names without their case: two that differ only by it are all looked up.
        private readonly bool namesAreDistinct;
        private readonly Func<DbDataReader, int[], object?[]?, T> read;
        private readonly object?[]? handlers;

        internal DbRowReader(string[] columnNames, Func<DbDataReader, int[], object?[]?, T> read, object?[]? handlers, bool isGenerated)
        {
            this.columnNames = columnNames;
            namesAreDistinct = columnNames.Distinct(StringComparer.OrdinalIgnoreCase).Count() == columnNames.Length;
            this.read = read;
            this.handlers = handlers;
            IsGenerated = isGenerated;
        }

        /// <summary>
        ///     True when the reader was written by the source generator at build time, false when it was
        ///     built at run time because the generator did not see the type. Both behave the same.
        /// </summary>
        public bool IsGenerated { get; }

        /// <summary>The column names the reader looks up, in the order of the ordinals it expects.</summary>
        public IReadOnlyList<string> ColumnNames => columnNames;

        /// <summary>Looks up every mapped column in the result set. Call it once per result set, before the rows.</summary>
        public int[] GetOrdinals(DbDataReader reader)
        {
            ArgumentNullException.ThrowIfNull(reader);

            var ordinals = new int[columnNames.Length];
            var i = 0;

            //A result set with the columns in the order of the type needs no lookup by name, which
            //a provider answers from a table it builds for each result set. From the first column
            //out of place, names are looked up again.
            if (namesAreDistinct)
            {
                for (var fields = Math.Min(columnNames.Length, reader.FieldCount); i < fields && string.Equals(reader.GetName(i), columnNames[i], StringComparison.Ordinal); ++i)
                    ordinals[i] = i;
            }

            for (; i < columnNames.Length; ++i)
                ordinals[i] = reader.GetOrdinal(columnNames[i]);
            return ordinals;
        }

        /// <summary>Reads the row the reader is positioned on.</summary>
        /// <param name="reader">A reader positioned on a row.</param>
        /// <param name="ordinals">What <see cref="GetOrdinals"/> returned for this result set.</param>
        public T Read(DbDataReader reader, int[] ordinals) => read(reader, ordinals, handlers);
    }
}
