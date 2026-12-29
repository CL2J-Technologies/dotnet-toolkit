using System.Reflection;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Descriptors;
using cl2j.Database.Keys;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     The <see cref="ColumnAttribute"/> a column hands to the 6.7 hooks carries every member of
    ///     the attribute, its key source and key generator included.
    /// </summary>
    public class ResolvedAttributeTests
    {
        //Every setting of the attribute; TypeId, of Attribute, is read-only.
        private static readonly PropertyInfo[] Members = typeof(ColumnAttribute)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanWrite)
            .ToArray();

        private static ColumnDescriptor Column(string property, Type? type = null)
            => TableDescriptorFactory.Create(type ?? typeof(RaRow), new TestProviderCommandBuilder().DatabaseFormatter)
                .Columns.Single(c => c.Property.Name == property);

        [Theory]
        [InlineData(typeof(RaRow), nameof(RaRow.Code), true)]
        [InlineData(typeof(RaRow), nameof(RaRow.Payload), false)]
        [InlineData(typeof(RaPrefixedRow), nameof(RaPrefixedRow.Id), true)]
        public void Every_member_of_the_attribute_is_carried_by_the_resolved_attribute(Type type, string property, bool isKey)
        {
            var column = Column(property, type);
            var declared = column.Property.GetCustomAttribute<ColumnAttribute>()!;

            var resolved = column.ResolvedAttribute;

            Assert.Equal(12, Members.Length);
            //IsKey is not what was declared but whether the column is a key, which a prefix makes it too.
            Assert.Equal(isKey, resolved.IsKey);
            Assert.All(Members.Where(m => m.Name != nameof(ColumnAttribute.IsKey)), member => Assert.Equal(member.GetValue(declared), member.GetValue(resolved)));
        }

        [Fact]
        public void The_key_source_and_the_key_generator_are_those_declared()
        {
            var resolved = Column(nameof(RaRow.Code)).ResolvedAttribute;

            Assert.Equal(KeySource.Caller, resolved.KeySource);
            Assert.Equal(typeof(RaKeyGenerator), resolved.KeyGenerator);
        }

        public sealed class RaKeyGenerator : KeyGenerator<string>
        {
            public override string NewKey(ColumnDescriptor column) => "ra";
        }

        [Table("RaPrefixedRow")]
        private sealed class RaPrefixedRow
        {
            [Column(Name = "Id", Length = 40, KeyPrefix = "ra_", KeyOrdering = KeyOrdering.Random)]
            public string Id { get; set; } = "";
        }

        [Table("RaRow")]
        private sealed class RaRow
        {
            [Column(Name = "RaCode", TypeName = "varchar(40)", Length = 40, Decimals = 2, Required = true,
                Default = "'ra'", KeySource = KeySource.Caller, KeyGenerator = typeof(RaKeyGenerator), IsKey = true)]
            public string Code { get; set; } = "";

            [Column(Json = true, Length = 200, Default = "'{}'")]
            public Dictionary<string, string> Payload { get; set; } = [];
        }
    }
}
