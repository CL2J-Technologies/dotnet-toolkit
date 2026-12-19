using cl2j.Database.DataAnnotations;

namespace cl2j.Database.IntegrationTests
{
    //The entities of ApplicationScenarioTestsBase. Each is shaped like an entity an application
    //declares today, and each has its own table, so no other test class shares it.

    /// <summary>
    ///     A row read and written through raw SQL with anonymous-object parameters, and through
    ///     <c>BuildSelectStatement</c>. One column of each common type, so "every mapped column"
    ///     means something.
    /// </summary>
    [Table("ScenarioTicket")]
    public sealed class ScenarioTicketRow
    {
        [Column(Name = "Id", IsKey = true, Length = 40, KeyGenerator = typeof(TktKeys))]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "Title", Length = 100)]
        public string Title { get; set; } = string.Empty;

        [Column(Name = "Status", Length = 20)]
        public string Status { get; set; } = string.Empty;

        [Column(Name = "Quantity")]
        public int Quantity { get; set; }

        [Column(Name = "Amount", Length = 18, Decimals = 2)]
        public decimal Amount { get; set; }

        [Column(Name = "Active")]
        public bool Active { get; set; }

        [Column(Name = "OpenedAt")]
        public DateTime OpenedAt { get; set; }
    }

    /// <summary>
    ///     A prefixed string key the library generates on insert, at exactly the column length:
    ///     <c>ord_</c> plus 32 hexadecimal digits is 36 characters.
    /// </summary>
    [Table("ScenarioOrder")]
    public sealed class ScenarioOrderRow
    {
        [Column(Name = "Id", IsKey = true, Length = 36, KeyGenerator = typeof(OrdKeys))]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "Reference", Length = 50)]
        public string Reference { get; set; } = string.Empty;
    }

    /// <summary>A natural string key: the caller chooses it, the library sends it.</summary>
    [Table("ScenarioCountry")]
    public sealed class ScenarioCountryRow
    {
        [Column(Name = "Code", IsKey = true, Length = 10)]
        public string Code { get; set; } = string.Empty;

        [Column(Name = "Name", Length = 100)]
        public string Name { get; set; } = string.Empty;
    }

    /// <summary>A composite key of a string and an int, both supplied by the caller.</summary>
    [Table("ScenarioOrderLine")]
    public sealed class ScenarioOrderLineRow
    {
        [Column(Name = "OrderCode", IsKey = true, Length = 40)]
        public string OrderCode { get; set; } = string.Empty;

        [Column(Name = "LineNumber", IsKey = true)]
        public int LineNumber { get; set; }

        [Column(Name = "Product", Length = 100)]
        public string Product { get; set; } = string.Empty;
    }

    /// <summary>An object stored in a <c>Json</c> column.</summary>
    public sealed class ScenarioAddress
    {
        public string Street { get; set; } = string.Empty;
        public string City { get; set; } = string.Empty;
        public int Floor { get; set; }
    }

    /// <summary>An object and a list, each stored in a <c>Json</c> column.</summary>
    [Table("ScenarioProfile")]
    public sealed class ScenarioProfileRow
    {
        [Column(Name = "Id", IsKey = true, Length = 40, KeyGenerator = typeof(PrfKeys))]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "Address", Json = true)]
        public ScenarioAddress? Address { get; set; }

        [Column(Name = "Tags", Json = true)]
        public List<string> Tags { get; set; } = [];
    }

    /// <summary>A computed property marked <c>Ignore</c>: no column, never written, never read.</summary>
    [Table("ScenarioInvoice")]
    public sealed class ScenarioInvoiceRow
    {
        [Column(Name = "Id", IsKey = true, Length = 40, KeyGenerator = typeof(InvKeys))]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "Total")]
        public int Total { get; set; }

        [Ignore]
        public string Display { get; set; } = string.Empty;
    }

    /// <summary>The parent of <see cref="ScenarioChildRow"/>.</summary>
    [Table("ScenarioParent")]
    public sealed class ScenarioParentRow
    {
        [Column(Name = "Id", IsKey = true, Length = 40, KeyGenerator = typeof(ParKeys))]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "Name", Length = 50)]
        public string Name { get; set; } = string.Empty;
    }

    /// <summary>A child row whose <c>ParentId</c> is a foreign key to <see cref="ScenarioParentRow"/>.</summary>
    [Table("ScenarioChild")]
    public sealed class ScenarioChildRow
    {
        [Column(Name = "Id", IsKey = true, Length = 40, KeyGenerator = typeof(ChdKeys))]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "ParentId", Length = 40)]
        [ForeignKey("FK_ScenarioChild_ScenarioParent", "ScenarioParent", "Id")]
        public string ParentId { get; set; } = string.Empty;

        [Column(Name = "Label", Length = 50)]
        public string Label { get; set; } = string.Empty;
    }

    /// <summary>The rows written inside a transaction, by <c>Execute</c> and by <c>BulkInsert</c>.</summary>
    [Table("ScenarioLedger")]
    public sealed class ScenarioLedgerRow
    {
        [Column(Name = "Id", IsKey = true, Length = 40)]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "Label", Length = 50)]
        public string Label { get; set; } = string.Empty;
    }
}
