using cl2j.Database.TypeHandlers;

namespace cl2j.Database.Descriptors
{
    /// <summary>
    ///     How one database writes the names and the column types of a table, as its command builder
    ///     does.
    /// </summary>
    /// <remarks>
    ///     A formatter is told apart by reference, never by <see cref="object.Equals(object)"/>: the
    ///     <see cref="TableDescriptor"/> of a type is kept for each instance, so two instances that
    ///     compare equal each get their own. What was kept for a formatter is dropped when the
    ///     formatter is collected. Create one formatter for a database and keep it: a new one on each
    ///     call would describe every type again.
    /// </remarks>
    public interface IDatabaseFormatter
    {
        string FormatTableName(string table, string? schema = null);

        string FormatColumnName(string name);

        string GetColumnDataType(ColumnDescriptor column);
        string GetColumnKeyType(ColumnDescriptor column);

        string FormatParameterName(string name);

        /// <summary>
        ///     The type handlers of the database this formatter describes, or <c>null</c> when it has
        ///     none.
        /// </summary>
        TypeHandlerCollection? TypeHandlers => null;
    }
}
