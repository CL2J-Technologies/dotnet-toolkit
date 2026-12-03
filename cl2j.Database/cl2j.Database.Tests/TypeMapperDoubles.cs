using cl2j.Database.DataAnnotations;
using cl2j.Database.Descriptors;
using cl2j.Database.Domain;
using cl2j.Database.TypeHandlers;

namespace cl2j.Database.Tests
{
    /// <summary>A mapper made of two functions, for a test; an answer left out is null.</summary>
    internal sealed class FunctionTypeMapper(
        Func<ColumnDescriptor, TypeHandler?>? handler = null,
        Func<ColumnDescriptor, string?>? columnType = null) : TypeMapper
    {
        public override TypeHandler? GetHandler(ColumnDescriptor column) => handler?.Invoke(column);

        public override string? GetColumnType(ColumnDescriptor column) => columnType?.Invoke(column);
    }

    /// <summary>The answers of one mapper, and those of another where the first has none.</summary>
    internal sealed class FirstOfTypeMappers(TypeMapper first, TypeMapper second) : TypeMapper
    {
        public override TypeHandler? GetHandler(ColumnDescriptor column) => first.GetHandler(column) ?? second.GetHandler(column);

        public override string? GetColumnType(ColumnDescriptor column) => first.GetColumnType(column) ?? second.GetColumnType(column);
    }

    internal sealed class ForwardingTypeMapper(TypeMapper inner) : DelegatingTypeMapper(inner);

    /// <summary>Rewrites the column type the inner mapper answers.</summary>
    internal sealed class RewritingTypeMapper(TypeMapper inner, Func<string, string> rewrite) : DelegatingTypeMapper(inner)
    {
        public override string? GetColumnType(ColumnDescriptor column)
            => base.GetColumnType(column) is { } type ? rewrite(type) : null;
    }

    /// <summary>Counts the questions asked about each column, named <c>Type.Property</c>.</summary>
    internal sealed class CountingTypeMapper(TypeMapper inner) : DelegatingTypeMapper(inner)
    {
        public List<string> Handlers { get; } = [];

        public List<string> ColumnTypes { get; } = [];

        public static string Name(ColumnDescriptor column) => $"{column.Property.DeclaringType!.Name}.{column.Property.Name}";

        public override TypeHandler? GetHandler(ColumnDescriptor column)
        {
            Handlers.Add(Name(column));
            return base.GetHandler(column);
        }

        public override string? GetColumnType(ColumnDescriptor column)
        {
            ColumnTypes.Add(Name(column));
            return base.GetColumnType(column);
        }
    }

    internal sealed class YesNoHandler : TypeHandler<bool, string>
    {
        public override string ToStored(bool value) => value ? "Y" : "N";

        public override bool FromStored(string value) => value == "Y";
    }

    //Not what AddTypeHandler accepts: only a mapper can hand these over.
    internal sealed class NullableStoredEmailHandler : TypeHandler<Email, int?>
    {
        public override int? ToStored(Email value) => null;

        public override Email FromStored(int? value) => new(string.Empty);
    }

    internal static class DomainTypeMapper
    {
        private static readonly TypeHandler[] DomainHandlers =
        [
            new EmailHandler(),
            new MoneyHandler(),
            new OrderIdHandler(),
            new PriorityAsTextHandler(),
        ];

        /// <summary>Hands over the domain handlers, and no column type.</summary>
        public static TypeMapper Handlers { get; } = new FunctionTypeMapper(
            c => Array.Find(DomainHandlers, h => h.ClrType == (Nullable.GetUnderlyingType(c.Property.PropertyType) ?? c.Property.PropertyType)));
    }

    //A string key and two DateTime columns, whose parameters depend on the declared type.
    [Table("Papers")]
    internal sealed class Paper
    {
        [Column(Key = KeyType.Key, Length = 40)]
        public string Id { get; set; } = null!;

        public DateTime Day { get; set; }

        public DateTime At { get; set; }

        [Column(Length = 40, Default = "'x'")]
        public string? Title { get; set; }
    }

    [Table("Readings")]
    internal sealed class Reading
    {
        public int Id { get; set; }

        public decimal Value { get; set; }
    }
}
