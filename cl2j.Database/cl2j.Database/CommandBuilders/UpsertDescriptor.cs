using cl2j.Database.Descriptors;
using cl2j.Database.Keys;

namespace cl2j.Database.CommandBuilders
{
    /// <summary>
    ///     What <c>Upsert</c> and <c>InsertIfNotExists</c> do on one table: the columns that say which
    ///     row is meant, and those each part writes. A command builder writes its statement from it.
    /// </summary>
    public sealed class UpsertDescriptor
    {
        //Also the start of the name a column the library did not describe gets.
        internal const string SearchPrefix = "cl2j_s_";

        /// <summary>The table written.</summary>
        public TableDescriptor Table { get; }

        /// <summary>
        ///     The columns that say which row is meant: the primary key when the call named none. In
        ///     the order of the table.
        /// </summary>
        public IReadOnlyList<ColumnDescriptor> Match { get; }

        /// <summary>The columns an insert writes: all of them but a key the server supplies.</summary>
        public IReadOnlyList<ColumnDescriptor> Insert { get; }

        /// <summary>
        ///     The columns an update writes: all of them but the primary key, <see cref="Match"/> and
        ///     those written by the insert only. May be empty, and the row found is then left as it is.
        /// </summary>
        public IReadOnlyList<ColumnDescriptor> Update { get; }

        /// <summary>True when <see cref="Match"/> is the primary key, all of it and nothing else.</summary>
        public bool MatchesKey { get; }

        //The reader of the key columns, built on the first call that reads them back.
        internal object? KeyReader { get; set; }

        /// <summary>
        ///     The name of the second parameter of a match column, for a statement that compares the
        ///     column with the value typed as a filter is (<c>varchar</c> for a <c>varchar</c> column)
        ///     and stores it typed as an insert does. No other parameter of the table takes it.
        /// </summary>
        public static string SearchParameterName(ColumnDescriptor column)
        {
            ArgumentNullException.ThrowIfNull(column);

            return column.SearchName ?? SearchPrefix + column.ParameterName;
        }

        private UpsertDescriptor(TableDescriptor table, List<ColumnDescriptor> match, List<ColumnDescriptor> insertOnly)
        {
            Table = table;
            Match = match.AsReadOnly();
            Insert = table.Columns.Where(c => c.KeySource != KeySource.Server).ToList().AsReadOnly();
            Update = table.Columns.Where(c => !c.IsKey && !match.Contains(c) && !insertOnly.Contains(c)).ToList().AsReadOnly();
            MatchesKey = match.Count == table.Keys.Count && match.All(c => c.IsKey);
        }

        //match and insertOnly are names of properties; no match means the primary key.
        internal static UpsertDescriptor Create(TableDescriptor table, IReadOnlyList<string>? match, IReadOnlyList<string>? insertOnly)
        {
            if (match is { Count: 0 })
                throw new ArgumentException("The match names no column.", nameof(match));

            var matched = match is null ? table.Keys.ToList() : ColumnsOf(table, match, nameof(match));
            if (matched.Count == 0)
                throw new InvalidOperationException($"'{table.Name}' has no key: name the columns that say which row is meant.");

            var serverKey = matched.Find(c => c.KeySource == KeySource.Server);
            if (serverKey is not null)
                throw new NotSupportedException(
                    $"'{table.Name}' cannot be matched on '{serverKey.Name}', a key the server supplies: use Insert for a new row and Update for an existing one, or match on another column.");

            return new UpsertDescriptor(table, matched, ColumnsOf(table, insertOnly ?? [], nameof(insertOnly)));
        }

        //In the order of the table, each once, whatever the order and the repeats of the names.
        private static List<ColumnDescriptor> ColumnsOf(TableDescriptor table, IReadOnlyList<string> properties, string argument)
        {
            var unknown = properties.FirstOrDefault(name => table.Columns.All(c => c.Property.Name != name));
            if (unknown is not null)
                throw new ArgumentException($"'{unknown}' is not a column of '{table.Name}'.", argument);

            return table.Columns.Where(c => properties.Contains(c.Property.Name)).ToList();
        }
    }
}
