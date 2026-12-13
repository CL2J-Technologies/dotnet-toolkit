using System.Reflection;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Helpers;

namespace cl2j.Database.Descriptors
{
    public static class DescriptorsHelpers
    {
        public static TableMetaData GetTableMetaData(this Type type)
        {
            var attr = type.GetAttribute<TableAttribute>();
            if (attr is not null && !string.IsNullOrEmpty(attr.Name))
                return new TableMetaData { Table = attr.Name, Schema = attr.Schema };

            return new TableMetaData { Table = type.Name };
        }

        public static IEnumerable<PropertyInfo> GetTableProperties(this Type type)
        {
            var properties = type.GetProperties().Where(x => x.CanRead && !x.HasAttribute<IgnoreAttribute>());
            return properties;
        }

        public static string GetColumnName(this PropertyInfo propertyInfo)
        {
            var attr = propertyInfo.GetAttribute<ColumnAttribute>();
            if (attr is not null && !string.IsNullOrEmpty(attr.Name))
                return attr.Name;

            return propertyInfo.Name;
        }

        public static List<ColumnDescriptor> GetKeys(this List<ColumnDescriptor> columns)
            => columns.GetKeys(c => c.Where(column => column.Name == "Id").Take(1));

        //byDefault is the key rule of a type that declares no key.
        internal static List<ColumnDescriptor> GetKeys(this List<ColumnDescriptor> columns, Func<List<ColumnDescriptor>, IEnumerable<ColumnDescriptor>> byDefault)
        {
            var list = new List<ColumnDescriptor>();

            foreach (var column in columns)
            {
                if (column.IsKey)
                    list.Add(column);
            }

            if (list.Count == 0)
            {
                foreach (var column in byDefault(columns))
                {
                    //The 6.7 translation of the convention: the attribute is rewritten as a plain
                    //key, which the kinds of key are still read from. The settings are unchanged.
                    var attr = new ColumnAttribute
                    {
                        Name = column.ColumnAtribute.Name,
                        TypeName = column.ColumnAtribute.TypeName,
                        Length = column.ColumnAtribute.Length,
                        Decimals = column.ColumnAtribute.Decimals,
                        Default = column.ColumnAtribute.Default,
                        Required = column.ColumnAtribute.Required,
                        Json = column.ColumnAtribute.Json,
                        Key = KeyType.Key
                    };
                    column.ColumnAtribute = attr;
                    column.IsKey = true;
                    list.Add(column);
                }
            }

            return list;
        }

    }
}
