using cl2j.Database.DataAnnotations;
using cl2j.Database.Keys;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     One entity type per concern. Descriptors are cached by type for the life of the
    ///     process, and the table name comes from the type, so two test classes sharing a type
    ///     would share a table and interfere.
    ///
    ///     <para>
    ///     These are the provider-neutral entities, shared by every provider's test project. Their
    ///     namespace stays <c>cl2j.Database.IntegrationTests</c> on purpose: the SQL Server-only
    ///     test files compile against them without a using directive.
    ///     </para>
    /// </summary>
    [Table("RoundTrip")]
    public sealed class RoundTripRow
    {
        [Column(Name = "Id", IsKey = true, KeySource = KeySource.Caller, Length = 50, KeyGenerator = typeof(StringKeys))]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "Name", Length = 100)]
        public string Name { get; set; } = string.Empty;

        [Column(Name = "Quantity")]
        public int Quantity { get; set; }
    }

    [Table("KeyBatch")]
    public sealed class KeyBatchRow
    {
        [Column(Name = "Id", IsKey = true, KeySource = KeySource.Caller, Length = 50, KeyGenerator = typeof(StringKeys))]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "Position")]
        public int Position { get; set; }
    }

    /// <summary>
    ///     The types that make materialisation interesting: nullable, temporal, Guid and JSON.
    /// </summary>
    [Table("ReaderShapes")]
    public sealed class ReaderShapesRow
    {
        [Column(Name = "Id", IsKey = true, KeySource = KeySource.Caller, Length = 50, KeyGenerator = typeof(StringKeys))]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "Text", Length = 100)]
        public string? Text { get; set; }

        [Column(Name = "Count")]
        public int Count { get; set; }

        [Column(Name = "Flag")]
        public bool Flag { get; set; }

        [Column(Name = "Moment")]
        public DateTimeOffset Moment { get; set; }

        [Column(Name = "Payload", Json = true)]
        public string? Payload { get; set; }
    }

    /// <summary>
    ///     Two plain text columns of the same shape. Used to show what ordinal binding does when
    ///     nothing about the types gives the mismatch away.
    /// </summary>
    [Table("TwoTexts")]
    public sealed class TwoTextsRow
    {
        [Column(Name = "Id", IsKey = true, KeySource = KeySource.Caller, Length = 50, KeyGenerator = typeof(StringKeys))]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "First", Length = 50)]
        public string? First { get; set; }

        [Column(Name = "Second", Length = 50)]
        public string? Second { get; set; }
    }

    /// <summary>
    ///     The three types whose column declarations could not hold their values: a long declared
    ///     int, a double declared decimal without precision, and a Guid declared varchar. See
    ///     issue #27.
    /// </summary>
    [Table("WideValues")]
    public sealed class WideValuesRow
    {
        [Column(Name = "Id", IsKey = true, KeySource = KeySource.Caller, Length = 50, KeyGenerator = typeof(StringKeys))]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "Big")]
        public long Big { get; set; }

        [Column(Name = "Ratio")]
        public double Ratio { get; set; }

        [Column(Name = "Ref")]
        public Guid Ref { get; set; }
    }

    /// <summary>
    ///     Nullable value types, which every branch of the type mapping used to miss. See #27.
    /// </summary>
    [Table("Nullable")]
    public sealed class NullableRow
    {
        [Column(Name = "Id", IsKey = true, KeySource = KeySource.Caller, Length = 50, KeyGenerator = typeof(StringKeys))]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "MaybeCount")]
        public int? MaybeCount { get; set; }

        [Column(Name = "MaybeWhen")]
        public DateTime? MaybeWhen { get; set; }

        [Column(Name = "MaybeRef")]
        public Guid? MaybeRef { get; set; }
    }

    [Table("Transacted")]
    public sealed class TransactedRow
    {
        [Column(Name = "Id", IsKey = true, KeySource = KeySource.Caller, Length = 50, KeyGenerator = typeof(StringKeys))]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "Label", Length = 50)]
        public string Label { get; set; } = string.Empty;
    }

    [Table("Bulk")]
    public sealed class BulkRow
    {
        [Column(Name = "Id", IsKey = true, KeySource = KeySource.Caller, Length = 50, KeyGenerator = typeof(StringKeys))]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "Position")]
        public int Position { get; set; }
    }

    /// <summary>
    ///     A varchar key, which is the shape issue #7 is about: a Unicode parameter compared
    ///     against it converts the column instead of the parameter, and the index stops being
    ///     usable.
    /// </summary>
    [Table("AnsiKeyed")]
    public sealed class AnsiKeyedRow
    {
        //A key the caller supplies, declared with a generator rather than as a plain key, and not by
        //preference: Insert once excluded the plain key columns from the column list, so a string key
        //declared that way was never written. See StringKeyInsertTests.
        [Column(Name = "Code", IsKey = true, KeySource = KeySource.Caller, Length = 50, KeyGenerator = typeof(StringKeys))]
        public string Code { get; set; } = string.Empty;

        [Column(Name = "Label", Length = 50)]
        public string Label { get; set; } = string.Empty;
    }

    /// <summary>
    ///     An int primary key, which the DDL declares <c>IDENTITY(1,1)</c>. The server supplies the
    ///     value, so the insert must leave the column out.
    /// </summary>
    [Table("IdentityKeyed")]
    public sealed class IdentityKeyedRow
    {
        [Column(Name = "Id", IsKey = true)]
        public int Id { get; set; }

        [Column(Name = "Label", Length = 50)]
        public string Label { get; set; } = string.Empty;
    }

    /// <summary>
    ///     A string primary key declared <c>IsKey = true</c>, which is the natural reading of
    ///     the annotation. Nobody generates that value, so the insert has to carry it.
    /// </summary>
    [Table("PlainKeyed")]
    public sealed class PlainKeyedRow
    {
        [Column(Name = "Code", IsKey = true, Length = 50)]
        public string Code { get; set; } = string.Empty;

        [Column(Name = "Label", Length = 50)]
        public string Label { get; set; } = string.Empty;
    }

    /// <summary>
    ///     The entity the IDatabase tests work on. Its key is generated, by a
    ///     key generator named on the column: the only string key that Insert fills in.
    /// </summary>
    [Table("Facade")]
    public sealed class FacadeRow
    {
        [Column(Name = "Id", IsKey = true, Length = 40, KeyGenerator = typeof(FacKeys))]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "Name", Length = 100)]
        public string Name { get; set; } = string.Empty;

        [Column(Name = "Quantity")]
        public int Quantity { get; set; }

        [Column(Name = "Moment")]
        public DateTimeOffset Moment { get; set; }
    }

    [Table("FacadeIdentity")]
    public sealed class FacadeIdentityRow
    {
        [Column(Name = "Id", IsKey = true)]
        public int Id { get; set; }

        [Column(Name = "Label", Length = 50)]
        public string Label { get; set; } = string.Empty;
    }

    /// <summary>
    ///     Two key columns, which QueryKey refuses: it takes one key value.
    /// </summary>
    [Table("TwoKeys")]
    public sealed class TwoKeysRow
    {
        [Column(Name = "First", IsKey = true, KeySource = KeySource.Caller, Length = 50, KeyGenerator = typeof(StringKeys))]
        public string First { get; set; } = string.Empty;

        [Column(Name = "Second", IsKey = true, KeySource = KeySource.Caller, Length = 50, KeyGenerator = typeof(StringKeys))]
        public string Second { get; set; } = string.Empty;
    }
}

namespace cl2j.Database.IntegrationTests
{
    /// <summary>The rows the streaming tests read: a position to check the order by, and a payload to give every row some weight.</summary>
    [Table("StreamRow")]
    public sealed class StreamRow
    {
        [Column(Name = "Id", IsKey = true, KeySource = KeySource.Caller, Length = 50, KeyGenerator = typeof(StringKeys))]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "Position")]
        public int Position { get; set; }

        [Column(Name = "Payload", Length = 200)]
        public string Payload { get; set; } = string.Empty;
    }
}
