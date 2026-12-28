using System.Data;
using cl2j.Database.Descriptors;
using cl2j.Database.Helpers;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     The rows of a bulk insert as a <see cref="DataTable"/>, made of what the library stores
    ///     for each column (<see cref="StoredValues"/>): the reference the bulk reader is compared
    ///     with, and what the tests of the stored types read.
    /// </summary>
    internal static class StoredTable
    {
        public static DataTable Create<T>(IEnumerable<T> items, string table, IEnumerable<ColumnDescriptor> columns)
        {
            var dataTable = new DataTable(table);
            var all = columns.ToList();

            foreach (var column in all)
            {
                if (column.Json)
                    dataTable.Columns.Add(column.Name, Types.TypeString);
                else
                    dataTable.Columns.Add(column.Name, Nullable.GetUnderlyingType(column.StoredType) ?? column.StoredType);
            }

            foreach (var item in items)
            {
                var values = new object[all.Count];

                var i = 0;
                foreach (var column in all)
                    values[i++] = StoredValues.Of(item, column);

                dataTable.Rows.Add(values);
            }

            return dataTable;
        }
    }
}
