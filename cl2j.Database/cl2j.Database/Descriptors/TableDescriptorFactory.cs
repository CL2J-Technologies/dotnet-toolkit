using System.Collections.Concurrent;
using System.Reflection;
using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Exceptions;
using cl2j.Database.Helpers;
using cl2j.Database.TypeHandlers;

namespace cl2j.Database.Descriptors
{
    public static class TableDescriptorFactory
    {
        private static readonly ColumnAttribute DefaultColumnAttribute = new();

        /// <summary>
        ///     Keyed on the formatter as well as the type, because the formatter decides every
        ///     quoted name in the descriptor. Keyed on the type alone, two providers with different
        ///     quoting would have shared one descriptor: whichever ran first would decide
        ///     <c>NameFormatted</c> for both, and the second would emit the first one's SQL. Not
        ///     reachable while only one provider exists, and wrong SQL rather than an error on the
        ///     day a second one is added. See issue #29.
        /// </summary>
        private static readonly ConcurrentDictionary<(Type Type, IDatabaseFormatter Formatter), TableDescriptor> TableDescriptors = [];

        public static TableDescriptor Create(Type type, IDatabaseFormatter formatter)
        {
            //The lambda overload, not the value one. C# evaluates arguments before the call, so
            //passing InternalCreate(...) directly ran the reflection on every invocation and threw
            //the result away whenever an entry already existed — 12 µs a call against 0.003 µs for
            //a lookup that hits. The dictionary was preventing a duplicate being stored, not the
            //work it exists to avoid.
            return TableDescriptors.GetOrAdd((type, formatter), key => InternalCreate(key.Type, key.Formatter));
        }

        //The one place the handler of a column is chosen, and with it the type the column stores. A
        //Json column is stored as its serialized text, whatever its type.
        private static void MapType(ColumnDescriptor column, IDatabaseFormatter formatter)
        {
            if (column.Json)
                return;

            if ((formatter as RelationalCommandBuilder)?.CustomTypeMapper is not { } mapper)
            {
                column.TypeHandler = formatter.TypeHandlers?.Find(column.Property.PropertyType);
                return;
            }

            if (mapper.GetHandler(column) is { } handler)
            {
                EnsureServes(handler, column.Property);
                column.TypeHandler = handler;
            }

            column.MappedType = new MappedColumnType(mapper, column);
        }

        private static void EnsureServes(TypeHandler handler, PropertyInfo property)
        {
            var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            var name = $"{property.ReflectedType!.Name}.{property.Name}";
            if (handler.ClrType != type)
                throw new DatabaseException($"The type mapper gave {name}, a '{type.Name}', the handler '{handler.GetType().Name}' of '{handler.ClrType.Name}'.");
            if (Nullable.GetUnderlyingType(handler.StoredType) is not null)
                throw new DatabaseException($"The type mapper gave {name} the handler '{handler.GetType().Name}', which stores a Nullable<>. A nullable property is served by a handler of the types it wraps.");
        }

        private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;

        private static TableDescriptor InternalCreate(Type type, IDatabaseFormatter formatter)
        {
            var properties = type.GetTableProperties();

            var columnsDescriptors = new List<ColumnDescriptor>();
            foreach (var property in properties)
            {
                var columnName = property.GetColumnName();
                var attribute = property.GetAttribute<ColumnAttribute>() ?? DefaultColumnAttribute;
                var foreignKey = property.GetAttribute<ForeignKeyAttribute>();
                columnsDescriptors.Add(new ColumnDescriptor
                {
                    Name = property.GetColumnName(),
                    NameFormatted = formatter.FormatColumnName(columnName),
                    Property = property,
                    ColumnAtribute = attribute,
                    //null is "not set": the attribute's empty default does not say anything.
                    TypeName = NullIfEmpty(attribute.TypeName),
                    Length = attribute.Length,
                    Decimals = attribute.Decimals,
                    Required = attribute.Required,
                    Json = attribute.Json,
                    Default = NullIfEmpty(attribute.Default),
                    ForeignKey = foreignKey is null ? null : new ColumnForeignKey(foreignKey.Name, foreignKey.ReferenceTable, foreignKey.ReferenceField, foreignKey.ReferenceSchema),
                    IsKey = attribute.Key != KeyType.None
                });
            }

            //Before the types, so that a type mapper sees the name a column is bound under.
            if (formatter is RelationalCommandBuilder builder)
                builder.NameParameters(columnsDescriptors);
            else
                ParameterNaming.Assign(columnsDescriptors, ParameterNaming.IsReadByAKnownDriver, StringComparer.OrdinalIgnoreCase);

            var tableMetaData = type.GetTableMetaData();
            var keys = columnsDescriptors.GetKeys();

            //Several key columns make one composite primary key, and none of them can be generated
            //by the server. The statements ask the column, which does not know its table.
            if (keys.Count > 1)
            {
                foreach (var key in keys)
                    key.IsPartOfCompositeKey = true;
            }

            //Last, so that a type mapper sees the whole column, its key included.
            foreach (var column in columnsDescriptors)
                MapType(column, formatter);

            //MapTable replaces both parts: a mapping without a schema does not keep the type's.
            var table = (formatter as RelationalCommandBuilder)?.MappedTable(type)
                ?? new TableName(tableMetaData.Table, tableMetaData.Schema);

            var tableDescriptor = new TableDescriptor
            {
                Name = table.Name,
                NameFormatted = formatter.FormatTableName(table.Name, table.Schema),
                Schema = table.Schema,
                DeclaredName = tableMetaData.Table,
                Keys = keys,
                Columns = columnsDescriptors
            };
            return tableDescriptor;
        }
    }
}
