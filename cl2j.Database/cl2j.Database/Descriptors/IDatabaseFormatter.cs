using cl2j.Database.TypeHandlers;

namespace cl2j.Database.Descriptors
{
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
