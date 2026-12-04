using System.Reflection;
using cl2j.Database.DataAnnotations;
using cl2j.Database.TypeHandlers;

namespace cl2j.Database.Descriptors
{
    public class ColumnDescriptor
    {
        public string Name { get; set; } = null!;
        public string NameFormatted { get; set; } = null!;

        private string? parameterName;

        /// <summary>
        ///     The name the parameter of this column is written and bound under: <see cref="Name"/>,
        ///     unless the driver would not read it, or would take it for the parameter of another
        ///     column of the type. Set once, by <see cref="TableDescriptorFactory"/>.
        /// </summary>
        public string ParameterName
        {
            get => parameterName ?? Name;
            internal set => parameterName = value;
        }

        /// <summary>Set when <see cref="Name"/> can be the name of a parameter as it is.</summary>
        internal bool KeepsName { get; set; }

        //What a parameter object of raw SQL is bound under. The caller wrote the names of its
        //properties in the SQL, so a name stays even where another differs by case alone.
        internal string ObjectParameterName => KeepsName ? Name : ParameterName;

        public PropertyInfo Property { get; set; } = null!;

        public ColumnAttribute ColumnAtribute { get; set; } = null!;

        /// <summary>
        ///     True when this column is one of several key columns of its table. Such a column is
        ///     always supplied by the caller: a server-generated key (identity, a Guid default) only
        ///     makes sense for a table with a single key column. Set once, by <see cref="TableDescriptorFactory"/>.
        /// </summary>
        public bool IsPartOfCompositeKey { get; set; }

        /// <summary>
        ///     The handler of this column on the database it was described for: the one registered
        ///     for the property's type, or the one its type mapper gave; <c>null</c> when it has none,
        ///     which is always the case of a <c>Json</c> column. Set once, by
        ///     <see cref="TableDescriptorFactory"/>.
        /// </summary>
        public TypeHandler? TypeHandler { get; internal set; }

        private Type? handledStoredType;

        /// <summary>
        ///     The type the database sees: the property type, or the handler's stored type. A
        ///     <see cref="Nullable{T}"/> property over a value stored type gives a nullable stored
        ///     type.
        /// </summary>
        public Type StoredType => TypeHandler is null ? Property.PropertyType : handledStoredType ??= GetHandledStoredType(TypeHandler);

        /// <summary>
        ///     The column type somebody named: <c>TypeName</c> on the property, else what the type
        ///     mapper of the database or the column's type handler names; <c>null</c> when the
        ///     provider chooses. It is written as it was given, length and precision included. A type
        ///     mapper is asked once, and a failure of it reads as <c>null</c> here:
        ///     <c>CREATE TABLE</c> throws it.
        /// </summary>
        public string? DeclaredType
        {
            get
            {
                if (!string.IsNullOrEmpty(ColumnAtribute.TypeName))
                    return ColumnAtribute.TypeName;

                return MappedType is null ? TypeHandler?.ColumnTypeOf(this) : MappedType.Named;
            }
        }

        /// <summary>
        ///     Set when the database has a type mapper of its own, which then answers for the column
        ///     type.
        /// </summary>
        internal MappedColumnType? MappedType { get; set; }

        private Type GetHandledStoredType(TypeHandler handler)
            => handler.StoredType.IsValueType && Nullable.GetUnderlyingType(Property.PropertyType) is not null
                ? typeof(Nullable<>).MakeGenericType(handler.StoredType)
                : handler.StoredType;

        public override string ToString()
        {
            return $"{Name} Column[Name={ColumnAtribute.Name}, TypeName={ColumnAtribute.TypeName}, Key={ColumnAtribute.Key}, Required={ColumnAtribute.Required}, Json={ColumnAtribute.Json}, Length={ColumnAtribute.Length}, Decimals={ColumnAtribute.Decimals}, Default={ColumnAtribute.Default}]";
        }
    }
}
