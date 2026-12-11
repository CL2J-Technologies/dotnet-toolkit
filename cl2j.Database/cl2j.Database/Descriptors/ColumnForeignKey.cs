namespace cl2j.Database.Descriptors
{
    /// <summary>
    ///     The foreign key a column declares: the constraint <c>CREATE TABLE</c> writes for it.
    /// </summary>
    /// <param name="Name">The name of the constraint.</param>
    /// <param name="ReferenceTable">The table the column references.</param>
    /// <param name="ReferenceField">The column of <paramref name="ReferenceTable"/> it references.</param>
    /// <param name="ReferenceSchema">The schema of <paramref name="ReferenceTable"/>, or <c>null</c> when none is named.</param>
    public sealed record ColumnForeignKey(string Name, string ReferenceTable, string ReferenceField, string? ReferenceSchema);
}
