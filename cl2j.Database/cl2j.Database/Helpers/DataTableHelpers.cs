using System.Data;
using cl2j.Database.Descriptors;

namespace cl2j.Database.Helpers
{
    public static class DataTableHelpers
    {
        public static DataTable CreateDataTable<T>(IEnumerable<T> items, string table, IEnumerable<ColumnDescriptor> columns)
        {
            var dataTable = new DataTable(table);

            //Columns
            foreach (var column in columns)
            {
                if (column.Json)
                    dataTable.Columns.Add(column.Name, Types.TypeString);
                else
                {
                    var storedType = Nullable.GetUnderlyingType(column.StoredType) ?? column.StoredType;
                    dataTable.Columns.Add(column.Name, storedType);
                }
            }

            //Rows
            var colCount = columns.Count();
            foreach (var item in items)
            {
                var values = new object[colCount];

                int i = 0;
                foreach (var column in columns)
                    values[i++] = StoredValues.Of(item, column);

                dataTable.Rows.Add(values);
            }

            return dataTable;
        }
    }
}
