using System.Reflection;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Keys;
using cl2j.Database.TypeHandlers;

namespace cl2j.Database.Descriptors
{
    public class ColumnDescriptor
    {
        public string Name { get; init; } = null!;
        public string NameFormatted { get; init; } = null!;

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

        //The second parameter of a column that an upsert matches on, given with the first.
        internal string? SearchName { get; set; }

        //What a parameter object of raw SQL is bound under. The caller wrote the names of its
        //properties in the SQL, so a name stays even where another differs by case alone.
        //A convention renames the column, never a parameter the caller wrote in SQL.
        internal string ObjectParameterName => NamedByConvention ? Property.Name : KeepsName ? Name : ParameterName;

        /// <summary>Set when a naming convention gave <see cref="Name"/> and it differs from the property's.</summary>
        internal bool NamedByConvention { get; set; }

        public PropertyInfo Property { get; init; } = null!;

        private ColumnAttribute columnAttribute = null!;

        /// <summary>
        ///     The settings as declared, on the attribute or in code. Set when the descriptor is made;
        ///     a descriptor is shared once it is cached, and is never written to: the attribute of a
        ///     described column is frozen, and writing to one of its settings throws
        ///     <see cref="InvalidOperationException"/>.
        /// </summary>
        public ColumnAttribute ColumnAttribute
        {
            get => columnAttribute;
            init => columnAttribute = value;
        }

        //While the factory builds the table: the key a convention chose, or a length it gave, is
        //written here before the descriptor is cached, and the attribute is frozen once the table
        //is complete (TableDescriptorFactory).
        internal void Redeclare(ColumnAttribute attribute) => columnAttribute = attribute;

        /// <summary>
        ///     The column type named for the column, written as given, length and precision included;
        ///     <c>null</c> or empty when none is named. Set once, by <see cref="TableDescriptorFactory"/>.
        /// </summary>
        public string? TypeName { get; internal set; }

        /// <summary>
        ///     The maximum length of the column, or the precision of a decimal; 0 when none is given.
        ///     Set once, by <see cref="TableDescriptorFactory"/>.
        /// </summary>
        public int Length { get; internal set; }

        /// <summary>
        ///     The scale of a decimal column. Set once, by <see cref="TableDescriptorFactory"/>.
        /// </summary>
        public int Decimals { get; internal set; }

        /// <summary>
        ///     True when the column cannot be NULL. Set once, by <see cref="TableDescriptorFactory"/>.
        /// </summary>
        public bool Required { get; internal set; }

        /// <summary>
        ///     True when the property is stored as its JSON text. Set once, by
        ///     <see cref="TableDescriptorFactory"/>.
        /// </summary>
        public bool Json { get; internal set; }

        /// <summary>
        ///     The default the column declares, as SQL; <c>null</c> or empty when it has none. Set
        ///     once, by <see cref="TableDescriptorFactory"/>.
        /// </summary>
        public string? Default { get; internal set; }

        /// <summary>
        ///     The foreign key the column declares, or <c>null</c> when it has none. Set once, by
        ///     <see cref="TableDescriptorFactory"/>.
        /// </summary>
        public ColumnForeignKey? ForeignKey { get; internal set; }

        /// <summary>
        ///     True when <see cref="ForeignKey"/> was given in code for the database this descriptor
        ///     was built for: its name is the one the constraint takes in that database's table.
        /// </summary>
        internal bool ForeignKeyNamedInCode { get; set; }

        /// <summary>
        ///     True when the column is part of the table's primary key, declared or by the convention
        ///     of a column named <c>Id</c> in a table that declares no key. Set once, by
        ///     <see cref="TableDescriptorFactory"/>.
        /// </summary>
        public bool IsKey { get; internal set; }

        /// <summary>
        ///     Who supplies the value of the key: the server, the <see cref="KeyGenerator"/> or the
        ///     caller; <c>null</c> when the column is not a key. Never <see cref="Keys.KeySource.Default"/>.
        ///     Set once, by <see cref="TableDescriptorFactory"/>, from what the key declares.
        /// </summary>
        public KeySource? KeySource { get; internal set; }

        /// <summary>
        ///     What makes the values of the key: the one that <c>Insert</c> and <c>BulkInsert</c> set
        ///     the property from when <see cref="KeySource"/> is <see cref="Keys.KeySource.Generator"/>,
        ///     and the one <c>NewKey</c> asks; <c>null</c> when the key has none. Set once, by
        ///     <see cref="TableDescriptorFactory"/>.
        /// </summary>
        public IKeyGenerator? KeyGenerator { get; internal set; }

        private ColumnAttribute? resolvedAttribute;

        /// <summary>
        ///     The settings this column carries, as the <see cref="ColumnAttribute"/> that 6.7 hooks
        ///     such as <c>GetJsonColumnType</c> take: built from the resolved settings, not read from
        ///     the attribute on the property. The name, the key source and the key generator come from
        ///     <see cref="ColumnAttribute"/>, which still holds them as declared, on the attribute or
        ///     in code. <c>IsKey</c> says whether the column is a key of its table, however that was
        ///     declared. Built on first use, once the descriptor is complete.
        /// </summary>
        internal ColumnAttribute ResolvedAttribute => resolvedAttribute ??= new ColumnAttribute
        {
            Name = ColumnAttribute.Name,
            TypeName = TypeName ?? string.Empty,
            Length = Length,
            Decimals = Decimals,
            IsKey = IsKey,
            Required = Required,
            Json = Json,
            Default = Default ?? string.Empty,
            KeySource = ColumnAttribute.KeySource,
            KeyGenerator = ColumnAttribute.KeyGenerator,
            KeyPrefix = ColumnAttribute.KeyPrefix,
            KeyOrdering = ColumnAttribute.KeyOrdering
        }.Freeze();

        /// <summary>
        ///     True when this column is one of several key columns of its table. Such a column is
        ///     never supplied by the server (<see cref="KeySource"/>): a server-generated key
        ///     (identity, a Guid default) only makes sense for a table with a single key column. Set
        ///     once, by <see cref="TableDescriptorFactory"/>.
        /// </summary>
        public bool IsPartOfCompositeKey
        {
            get => isPartOfCompositeKey;
            init => isPartOfCompositeKey = value;
        }

        private bool isPartOfCompositeKey;

        //While the factory builds the table, once its keys are known.
        internal void BelongsToACompositeKey() => isPartOfCompositeKey = true;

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
                if (!string.IsNullOrEmpty(TypeName))
                    return TypeName;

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
            //The declared name has no setting of its own: it is read from the attribute, so the text
            //stays what 6.7 wrote.
            return $"{Name} Column[Name={ColumnAttribute.Name}, TypeName={TypeName}, Key={(IsKey ? "Key" : "None")}, Required={Required}, Json={Json}, Length={Length}, Decimals={Decimals}, Default={Default}]";
        }
    }
}
