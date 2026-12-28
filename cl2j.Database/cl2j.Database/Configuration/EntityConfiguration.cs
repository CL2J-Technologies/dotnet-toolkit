using cl2j.Database.DataAnnotations;
using cl2j.Database.Descriptors;
using cl2j.Database.Keys;

namespace cl2j.Database.Configuration
{
    /// <summary>
    ///     What <c>Entity&lt;T&gt;</c> recorded for one type on one database: the table, and the
    ///     settings of each property it named. Every <c>Entity&lt;T&gt;</c> call for the same type and
    ///     database records into the same one, so the calls accumulate and the last one wins for a
    ///     setting. Read when the descriptor of the type is built.
    /// </summary>
    internal sealed class EntityConfiguration(Type type)
    {
        private readonly Dictionary<string, ColumnConfiguration> columns = new(StringComparer.Ordinal);

        public Type Type { get; } = type;

        /// <summary>The table <c>Table</c> named, or <c>null</c> when it was not called.</summary>
        public TableName? Table { get; set; }

        /// <summary>The settings of a property, made the first time it is named.</summary>
        public ColumnConfiguration Column(string property)
        {
            if (!columns.TryGetValue(property, out var column))
            {
                column = new ColumnConfiguration();
                columns.Add(property, column);
            }
            return column;
        }

        /// <summary>The settings of a property, or <c>null</c> when the code never named it.</summary>
        public ColumnConfiguration? Find(string property) => columns.GetValueOrDefault(property);

        /// <summary>The settings of every property the code named, by property name.</summary>
        public IEnumerable<KeyValuePair<string, ColumnConfiguration>> Columns => columns;
    }

    /// <summary>
    ///     The settings code gave one property; <c>null</c> for one it left to the attribute.
    /// </summary>
    internal sealed class ColumnConfiguration
    {
        /// <summary>True after <c>Column</c> or <c>Key</c>, false after <c>Ignore</c>: the last one wins.</summary>
        public bool Included { get; set; }

        public string? Name { get; set; }
        public string? TypeName { get; set; }
        public int? Length { get; set; }
        public int? Decimals { get; set; }
        public bool? Required { get; set; }
        public bool? Json { get; set; }
        public string? Default { get; set; }
        public ColumnForeignKey? ForeignKey { get; set; }

        /// <summary>Set by <c>Key</c>: the property is a key, beside those the attributes declare.</summary>
        public bool IsKey { get; set; }

        /// <summary>Set by <c>FromServer</c> and <c>FromCaller</c>.</summary>
        public KeySource? KeySource { get; set; }

        /// <summary>The type of the generator <c>Generated</c> was given or named.</summary>
        public Type? KeyGeneratorType { get; set; }

        /// <summary>The generator <c>Generated</c> was given; <c>null</c> when it named a type.</summary>
        public IKeyGenerator? KeyGenerator { get; set; }

        /// <summary>True when the code says where the value of the key comes from.</summary>
        public bool DeclaresKeySource => KeySource is not null || KeyGeneratorType is not null;

        /// <summary>
        ///     The attribute the column is described from: <paramref name="attribute"/> with every
        ///     setting the code gave replaced. A source of the key given in code replaces the whole
        ///     key declaration of the attribute; a key declared without one keeps the attribute's,
        ///     and is a plain key when the attribute declares none, as a column made a key by the
        ///     <c>Id</c> convention is.
        /// </summary>
        public ColumnAttribute Over(ColumnAttribute attribute)
        {
            var declaresSource = DeclaresKeySource;
            return new ColumnAttribute
            {
                Name = Name ?? attribute.Name,
                TypeName = TypeName ?? attribute.TypeName,
                Length = Length ?? attribute.Length,
                Decimals = Decimals ?? attribute.Decimals,
                Required = Required ?? attribute.Required,
                Json = Json ?? attribute.Json,
                Default = Default ?? attribute.Default,
                IsKey = attribute.IsKey || IsKey || declaresSource,
                KeySource = declaresSource ? KeySource ?? Keys.KeySource.Default : attribute.KeySource,
                KeyGenerator = declaresSource ? KeyGeneratorType : attribute.KeyGenerator,
                KeyPrefix = declaresSource ? null : attribute.KeyPrefix,
                KeyOrdering = declaresSource ? Keys.KeyOrdering.TimeOrdered : attribute.KeyOrdering
            };
        }
    }
}
