namespace cl2j.Database.Descriptors
{
    public class TableDescriptor
    {
        public string Name { get; set; } = null!;
        public string NameFormatted { get; set; } = null!;

        /// <summary>
        ///     The declared schema, or <c>null</c> when the type does not name one. Kept apart from
        ///     <see cref="NameFormatted"/> because a catalog query needs the two separately.
        /// </summary>
        public string? Schema { get; set; }

        public List<ColumnDescriptor> Columns { get; set; } = [];
        public List<ColumnDescriptor> Keys { get; set; } = [];

        //0 until asked, then 1 or 2: asked on every query, answered from the columns once.
        private int typeHandlers;

        /// <summary>True when a column has a type handler.</summary>
        internal bool HasTypeHandler
        {
            get
            {
                if (typeHandlers == 0)
                    typeHandlers = Columns.Exists(c => c.TypeHandler is not null) ? 1 : 2;

                return typeHandlers == 1;
            }
        }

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
