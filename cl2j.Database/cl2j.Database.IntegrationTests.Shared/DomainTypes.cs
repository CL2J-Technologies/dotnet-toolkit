using cl2j.Database.TypeHandlers;

namespace cl2j.Database.Domain
{
    //Domain types stored through a type handler. Shared by the unit tests, which link this file, and
    //by the integration suite, so that both prove the same types.

    public sealed record Email(string Address);

    public readonly record struct Money(decimal Amount);

    public readonly record struct OrderId(int Value);

    public readonly record struct BigOrderId(long Value);

    public readonly record struct CustomerId(Guid Value);

    public readonly record struct DocumentId(string Value);

    public enum Priority
    {
        Low,
        Normal,
        High,
    }

    public sealed class EmailHandler : TypeHandler<Email, string>
    {
        public override string ToStored(Email value) => value.Address;

        public override Email FromStored(string value) => new(value);
    }

    public sealed class MoneyHandler : TypeHandler<Money, decimal>
    {
        public override decimal ToStored(Money value) => value.Amount;

        public override Money FromStored(decimal value) => new(value);
    }

    public sealed class OrderIdHandler : TypeHandler<OrderId, int>
    {
        public override int ToStored(OrderId value) => value.Value;

        public override OrderId FromStored(int value) => new(value);
    }

    public sealed class BigOrderIdHandler : TypeHandler<BigOrderId, long>
    {
        public override long ToStored(BigOrderId value) => value.Value;

        public override BigOrderId FromStored(long value) => new(value);
    }

    public sealed class CustomerIdHandler : TypeHandler<CustomerId, Guid>
    {
        public override Guid ToStored(CustomerId value) => value.Value;

        public override CustomerId FromStored(Guid value) => new(value);
    }

    public sealed class DocumentIdHandler : TypeHandler<DocumentId, string>
    {
        public override string ToStored(DocumentId value) => value.Value;

        public override DocumentId FromStored(string value) => new(value);
    }

    public sealed class PriorityAsTextHandler : TypeHandler<Priority, string>
    {
        public override string ToStored(Priority value) => value.ToString();

        public override Priority FromStored(string value) => Enum.Parse<Priority>(value);
    }
}
