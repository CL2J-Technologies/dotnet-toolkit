using cl2j.Database.DataAnnotations;
using cl2j.Database.Keys;

namespace cl2j.Database.Tests
{
    //Each name is unique to this suite: descriptors and row readers are cached by type for the process.

    [Table("TpIdentity")]
    public sealed class TpIdentityRow
    {
        [Column(Name = "Id", IsKey = true)]
        public int Id { get; set; }

        [Column(Name = "Label", Length = 50)]
        public string Label { get; set; } = string.Empty;
    }

    [Table("TpIdentityLong")]
    public sealed class TpIdentityLongRow
    {
        [Column(Name = "Id", IsKey = true)]
        public long Id { get; set; }

        [Column(Name = "Label", Length = 50)]
        public string Label { get; set; } = string.Empty;
    }

    [Table("TpGuidKey")]
    public sealed class TpGuidKeyRow
    {
        [Column(Name = "Id", IsKey = true)]
        public Guid Id { get; set; }

        [Column(Name = "Label", Length = 50)]
        public string Label { get; set; } = string.Empty;
    }

    [Table("TpStringKey")]
    public sealed class TpStringKeyRow
    {
        [Column(Name = "Id", IsKey = true, Length = 20)]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "Label", Length = 50)]
        public string Label { get; set; } = string.Empty;
    }

    [Table("TpUnboundedKey")]
    public sealed class TpUnboundedKeyRow
    {
        [Column(Name = "Code", IsKey = true)]
        public string Code { get; set; } = string.Empty;
    }

    [Table("TpCallerKey")]
    public sealed class TpCallerKeyRow
    {
        [Column(Name = "Id", IsKey = true, KeySource = KeySource.Caller, Length = 20, KeyGenerator = typeof(StringKeys))]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "Label", Length = 50)]
        public string Label { get; set; } = string.Empty;
    }

    [Table("TpGeneratedKey")]
    public sealed class TpGeneratedKeyRow
    {
        [Column(Name = "Id", IsKey = true, Length = 20, KeyGenerator = typeof(StringKeys))]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "Label", Length = 50)]
        public string Label { get; set; } = string.Empty;
    }

    [Table("TpSchemaRow", Schema = "tpschema")]
    public sealed class TpSchemaRow
    {
        [Column(Name = "Id", IsKey = true, Length = 20)]
        public string Id { get; set; } = string.Empty;
    }

    [Table("TpUnsupportedKey")]
    public sealed class TpUnsupportedKeyRow
    {
        [Column(Name = "Id", IsKey = true)]
        public short Id { get; set; }
    }

    /// <summary>
    ///     One column per branch of the data-type skeleton.
    /// </summary>
    [Table("TpColumns")]
    public sealed class TpColumnsRow
    {
        [Column(Name = "Declared", TypeName = "CUSTOMTYPE")]
        public int Declared { get; set; }

        [Column(Name = "Document", Json = true)]
        public string? Document { get; set; }

        [Column(Name = "BoundedDocument", Json = true, Length = 200)]
        public string? BoundedDocument { get; set; }

        [Column(Name = "Plain")]
        public int Plain { get; set; }

        [Column(Name = "Optional")]
        public int? Optional { get; set; }

        [Column(Name = "Kind")]
        public TpKind Kind { get; set; }

        [Column(Name = "Unmapped")]
        public Version? Unmapped { get; set; }

        [Column(Name = "WithDefault", Default = "7")]
        public int WithDefault { get; set; }

        [Column(Name = "Price", Length = 18, Decimals = 2)]
        public decimal Price { get; set; }

        [Column(Name = "NoPrecision")]
        public decimal NoPrecision { get; set; }

        [Column(Name = "DeclaredWithDefault", TypeName = "CUSTOMTYPE", Default = "1")]
        public int DeclaredWithDefault { get; set; }
    }

    public enum TpKind
    {
        None,
        Some
    }

    /// <summary>
    ///     The entity the <c>TableOperations</c> paths run against.
    /// </summary>
    [Table("TpPrep")]
    public sealed class TpPrepRow
    {
        [Column(Name = "Id", IsKey = true, Length = 20)]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "Name", Length = 50)]
        public string Name { get; set; } = string.Empty;

        [Column(Name = "Count")]
        public int Count { get; set; }
    }

    /// <summary>
    ///     A query-by-example object: one column, so one predicate and one parameter.
    /// </summary>
    [Table("TpPrep")]
    public sealed class TpPrepFilter
    {
        [Column(Name = "Name", Length = 50)]
        public string Name { get; set; } = string.Empty;
    }

    [Table("TpBulkIdentity")]
    public sealed class TpBulkIdentityRow
    {
        [Column(Name = "Id", IsKey = true)]
        public int Id { get; set; }

        [Column(Name = "Label", Length = 50)]
        public string Label { get; set; } = string.Empty;
    }

    [Table("TpBulkGuid")]
    public sealed class TpBulkGuidRow
    {
        [Column(Name = "Id", IsKey = true)]
        public Guid Id { get; set; }

        [Column(Name = "Label", Length = 50)]
        public string Label { get; set; } = string.Empty;
    }

    [Table("TpBulkString")]
    public sealed class TpBulkStringRow
    {
        [Column(Name = "Code", IsKey = true, Length = 20)]
        public string Code { get; set; } = string.Empty;

        [Column(Name = "Label", Length = 50)]
        public string Label { get; set; } = string.Empty;
    }
}
