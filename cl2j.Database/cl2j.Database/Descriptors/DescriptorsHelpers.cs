using System.Reflection;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Helpers;

namespace cl2j.Database.Descriptors
{
    internal static class DescriptorsHelpers
    {
        internal static TableMetaData GetTableMetaData(this Type type)
        {
            var attr = type.GetAttribute<TableAttribute>();
            if (attr is not null && !string.IsNullOrEmpty(attr.Name))
                return new TableMetaData { Table = attr.Name, Schema = attr.Schema };

            return new TableMetaData { Table = type.Name };
        }

        internal static IEnumerable<PropertyInfo> GetTableProperties(this Type type)
        {
            var properties = type.GetProperties().Where(x => x.CanRead && !x.HasAttribute<IgnoreAttribute>());
            return properties;
        }

        internal static string GetColumnName(this PropertyInfo propertyInfo)
        {
            var attr = propertyInfo.GetAttribute<ColumnAttribute>();
            if (attr is not null && !string.IsNullOrEmpty(attr.Name))
                return attr.Name;

            return propertyInfo.Name;
        }

        internal static List<ColumnDescriptor> GetKeys(this List<ColumnDescriptor> columns)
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
                    //The convention: the attribute is rewritten as a plain key. The settings are
                    //unchanged.
                    var attr = new ColumnAttribute
                    {
                        Name = column.ColumnAttribute.Name,
                        TypeName = column.ColumnAttribute.TypeName,
                        Length = column.ColumnAttribute.Length,
                        Decimals = column.ColumnAttribute.Decimals,
                        Default = column.ColumnAttribute.Default,
                        Required = column.ColumnAttribute.Required,
                        Json = column.ColumnAttribute.Json,
                        IsKey = true
                    };
                    column.ColumnAttribute = attr;
                    column.IsKey = true;
                    list.Add(column);
                }
            }

            return list;
        }

    }
}
