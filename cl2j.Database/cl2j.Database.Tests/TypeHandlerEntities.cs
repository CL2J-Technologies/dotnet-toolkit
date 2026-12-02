using cl2j.Database.DataAnnotations;
using cl2j.Database.Domain;

namespace cl2j.Database.Tests
{
    [Table("Contacts")]
    internal sealed class Contact
    {
        [Column(Key = KeyType.Key)]
        public OrderId Id { get; set; }

        [Column(Length = 100)]
        public Email Email { get; set; } = null!;

        public Email? Backup { get; set; }

        [Column(Length = 18, Decimals = 2)]
        public Money Total { get; set; }

        [Column(Length = 18, Decimals = 2)]
        public Money? Discount { get; set; }

        [Column(Length = 10)]
        public Priority Priority { get; set; }

        [Column(Length = 10)]
        public Priority? Previous { get; set; }

        public OrderId? Parent { get; set; }
    }

    internal sealed class BigKeyed
    {
        [Column(Key = KeyType.Key)]
        public BigOrderId Id { get; set; }
    }

    internal sealed class CustomerKeyed
    {
        [Column(Key = KeyType.Key)]
        public CustomerId Id { get; set; }
    }

    internal sealed class DocumentKeyed
    {
        [Column(Key = KeyType.Key, Length = 40)]
        public DocumentId Id { get; set; }

        [Column(Length = 40)]
        public string? Title { get; set; }
    }

    internal sealed class UnboundedDocumentKeyed
    {
        [Column(Key = KeyType.Key)]
        public DocumentId Id { get; set; }
    }

    internal sealed class OrderLine
    {
        [Column(Key = KeyType.Key)]
        public OrderId Order { get; set; }

        [Column(Key = KeyType.Key)]
        public int Line { get; set; }
    }

    internal sealed class DeclaredContact
    {
        [Column(TypeName = "citext")]
        public Email Typed { get; set; } = null!;

        [Column(Json = true)]
        public Email Document { get; set; } = null!;

        [Column(Required = true, Length = 50)]
        public Email Needed { get; set; } = null!;
    }

    //Handled columns and no handled enum: the generated reader serves it.
    [Table("Mailboxes")]
    internal sealed class Mailbox
    {
        public OrderId Id { get; set; }

        [Column(Required = true)]
        public Email Email { get; set; } = null!;

        public Email? Backup { get; set; }

        public Money Total { get; set; }

        public Money? Discount { get; set; }

        public OrderId? Parent { get; set; }

        //No handler: only a provider knows it, and it is read by cast.
        public string[]? Tags { get; set; }
    }

    //Built-in columns only: the generated reader serves it on a database that handles none of them.
    [Table("Toggles")]
    internal sealed class Toggle
    {
        public int Id { get; set; }

        public bool Active { get; set; }

        public bool? Archived { get; set; }

        public string? Label { get; set; }
    }

    internal sealed class MoneyWithoutPrecision
    {
        public Money Total { get; set; }
    }
}
