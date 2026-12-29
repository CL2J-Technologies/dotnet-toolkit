using cl2j.Database.DataAnnotations;
using cl2j.Database.Keys;

namespace cl2j.Database.IntegrationTests
{
    //The entities of the table view tests, one per kind of key and one with a foreign key.

    public interface ILabelled
    {
        string Label { get; set; }
    }

    [Table("ViewItems")]
    public sealed class ViewItem : ILabelled
    {
        [Column(IsKey = true)]
        public int Id { get; set; }

        [Column(Length = 100)]
        public string Label { get; set; } = string.Empty;

        public int Quantity { get; set; }
    }

    [Table("ViewTagged")]
    public sealed class ViewTagged : ILabelled
    {
        [Column(IsKey = true, Length = 40, KeyGenerator = typeof(TgKeys))]
        public string Id { get; set; } = string.Empty;

        [Column(Length = 100)]
        public string Label { get; set; } = string.Empty;
    }

    [Table("ViewCaller")]
    public sealed class ViewCaller : ILabelled
    {
        [Column(IsKey = true, KeySource = KeySource.Caller, Length = 40, KeyGenerator = typeof(StringKeys))]
        public string Id { get; set; } = string.Empty;

        [Column(Length = 100)]
        public string Label { get; set; } = string.Empty;
    }

    [Table("ViewGuids")]
    public sealed class ViewGuid : ILabelled
    {
        [Column(IsKey = true)]
        public Guid Id { get; set; }

        [Column(Length = 100)]
        public string Label { get; set; } = string.Empty;
    }

    [Table("ViewCodes")]
    public sealed class ViewCode : ILabelled
    {
        [Column(IsKey = true, Length = 40)]
        public string Code { get; set; } = string.Empty;

        [Column(Length = 100)]
        public string Label { get; set; } = string.Empty;
    }

    [Table("ViewPairs")]
    public sealed class ViewPair : ILabelled
    {
        [Column(IsKey = true, KeySource = KeySource.Caller, Length = 40, KeyGenerator = typeof(StringKeys))]
        public string First { get; set; } = string.Empty;

        [Column(IsKey = true, KeySource = KeySource.Caller, Length = 40, KeyGenerator = typeof(StringKeys))]
        public string Second { get; set; } = string.Empty;

        [Column(Length = 100)]
        public string Label { get; set; } = string.Empty;
    }

    [Table("ViewParents")]
    public sealed class ViewParent
    {
        [Column(IsKey = true, Length = 20)]
        public string Id { get; set; } = string.Empty;
    }

    [Table("ViewChildren")]
    public sealed class ViewChild
    {
        [Column(IsKey = true)]
        public int Id { get; set; }

        [Column(Length = 20)]
        [ForeignKey("FK_ViewChildren_ViewParents", "ViewParents", "Id")]
        public string ParentId { get; set; } = string.Empty;
    }
}
