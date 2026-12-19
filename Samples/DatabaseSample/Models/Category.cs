using cl2j.Database.DataAnnotations;
using cl2j.Database.Descriptors;
using cl2j.Database.Keys;

namespace DatabaseSample.Models
{
    [Table("Cat")]
    public record Category
    {
        [Column(IsKey = true, Length = 36, KeyGenerator = typeof(CategoryKeyGenerator))]
        public string CategoryId { get; set; } = null!;

        [Column(Length = 50)]
        public string Name { get; set; } = null!;

        public override string ToString()
        {
            return $"{CategoryId} [Name={Name}]";
        }
    }

    /// <summary>Makes the key of a category: a new Guid as 32 hexadecimal digits.</summary>
    public sealed class CategoryKeyGenerator : KeyGenerator<string>
    {
        public override string NewKey(ColumnDescriptor column) => Guid.NewGuid().ToString("N");
    }
}
