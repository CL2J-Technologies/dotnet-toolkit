namespace cl2j.Database.Descriptors
{
    public class TableDescriptor
    {
        public string Name { get; init; } = null!;
        public string NameFormatted { get; init; } = null!;

        /// <summary>
        ///     The declared schema, or <c>null</c> when the type does not name one. Kept apart from
        ///     <see cref="NameFormatted"/> because a catalog query needs the two separately.
        /// </summary>
        public string? Schema { get; init; }

        /// <summary>
        ///     The columns of the table. The descriptor is cached and shared by every call on the
        ///     database: a builder reads it and does not change it, and the list it holds is read-only.
        /// </summary>
        public IReadOnlyList<ColumnDescriptor> Columns { get; init; } = [];

        /// <summary>The key columns, in the order the type declares them; read-only, as <see cref="Columns"/>.</summary>
        public IReadOnlyList<ColumnDescriptor> Keys { get; init; } = [];

        /// <summary>
        ///     The table the type names itself, by <c>[Table]</c> or by its own name, whichever table
        ///     this descriptor is for. <c>null</c> for a descriptor the library did not build.
        /// </summary>
        internal string? DeclaredName { get; set; }

        /// <summary>
        ///     The descriptor this one was made from to name another table, which maps the same columns
        ///     the same way. <c>null</c> for any other.
        /// </summary>
        internal TableDescriptor? Origin { get; private set; }

        /// <summary>
        ///     True when <c>Entity&lt;T&gt;</c> configured the type on the database this descriptor was
        ///     built for: its mapping may then differ from one database to the next.
        /// </summary>
        internal bool IsConfiguredInCode { get; set; }

        /// <summary>
        ///     True when the conventions of the database this descriptor was built for changed what a
        ///     read maps: its mapping may then differ from one database to the next.
        /// </summary>
        internal bool IsChangedByConvention { get; set; }

        /// <summary>
        ///     The same mapping in another table. Not kept anywhere: its name may only be known at run
        ///     time.
        /// </summary>
        internal TableDescriptor MoveTo(TableName table, IDatabaseFormatter formatter) => new()
        {
            Name = table.Name,
            NameFormatted = formatter.FormatTableName(table.Name, table.Schema),
            Schema = table.Schema,
            Columns = Columns,
            Keys = Keys,
            DeclaredName = DeclaredName,
            IsConfiguredInCode = IsConfiguredInCode,
            IsChangedByConvention = IsChangedByConvention,
            Origin = Origin ?? this
        };

        //0 until asked, then 1 or 2: asked on every query, answered from the columns once.
        private int typeHandlers;

        /// <summary>True when a column has a type handler.</summary>
        internal bool HasTypeHandler
        {
            get
            {
                if (typeHandlers == 0)
                    typeHandlers = Columns.Any(c => c.TypeHandler is not null) ? 1 : 2;

                return typeHandlers == 1;
            }
        }

        private ColumnDescriptor[]? keyColumns;

        /// <summary>The columns marked as keys, in column order: what a key is bound from.</summary>
        internal ColumnDescriptor[] KeyColumns => keyColumns ??= [.. Columns.Where(c => c.IsKey)];

        /// <summary>
        ///     The key an insert reads back, as the formatter last asked about decided it;
        ///     <see cref="CommandBuilders.KeyRules.ReadBackKey"/> keeps it here.
        /// </summary>
        internal ReadBack? KnownReadBack { get; set; }

        internal sealed record ReadBack(IDatabaseFormatter Formatter, ColumnDescriptor? Key);

        public bool IsKey(ColumnDescriptor column)
        {
            return Keys.Any(c => c == column);
        }

        public override string ToString()
        {
            return $"{Name}";
        }
    }
}
