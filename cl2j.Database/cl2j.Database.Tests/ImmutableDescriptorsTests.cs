using System.Runtime.CompilerServices;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Descriptors;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     The descriptors a command builder receives are cached and shared by every call on the
    ///     database: a builder reads them and cannot write to them, through a setter or through the
    ///     lists of columns and keys.
    /// </summary>
    public class ImmutableDescriptorsTests
    {
        public static TheoryData<Type, string> Properties => new()
        {
            { typeof(ColumnDescriptor), nameof(ColumnDescriptor.Name) },
            { typeof(ColumnDescriptor), nameof(ColumnDescriptor.NameFormatted) },
            { typeof(ColumnDescriptor), nameof(ColumnDescriptor.Property) },
            { typeof(ColumnDescriptor), nameof(ColumnDescriptor.ColumnAttribute) },
            { typeof(ColumnDescriptor), nameof(ColumnDescriptor.IsPartOfCompositeKey) },
            { typeof(TableDescriptor), nameof(TableDescriptor.Name) },
            { typeof(TableDescriptor), nameof(TableDescriptor.NameFormatted) },
            { typeof(TableDescriptor), nameof(TableDescriptor.Schema) },
            { typeof(TableDescriptor), nameof(TableDescriptor.Columns) },
            { typeof(TableDescriptor), nameof(TableDescriptor.Keys) },
        };

        [Theory]
        [MemberData(nameof(Properties))]
        public void A_public_property_of_a_descriptor_can_only_be_set_when_the_descriptor_is_made(Type type, string name)
        {
            var setter = type.GetProperty(name)!.SetMethod!;

            Assert.True(setter.IsPublic);
            Assert.Contains(setter.ReturnParameter.GetRequiredCustomModifiers(), m => m == typeof(IsExternalInit));
        }

        [Theory]
        [InlineData(nameof(TableDescriptor.Columns))]
        [InlineData(nameof(TableDescriptor.Keys))]
        public void The_columns_and_the_keys_are_read_only_lists(string name)
        {
            Assert.Equal(typeof(IReadOnlyList<ColumnDescriptor>), typeof(TableDescriptor).GetProperty(name)!.PropertyType);
        }

        [Theory]
        [InlineData(nameof(TableDescriptor.Columns))]
        [InlineData(nameof(TableDescriptor.Keys))]
        public void The_list_of_a_cached_descriptor_cannot_be_cast_to_something_that_changes(string name)
        {
            var descriptor = TableDescriptorFactory.Create(typeof(Parcel), new TestProviderCommandBuilder());
            var list = (IReadOnlyList<ColumnDescriptor>)typeof(TableDescriptor).GetProperty(name)!.GetValue(descriptor)!;

            Assert.False(list is List<ColumnDescriptor>);
            Assert.False(list is ColumnDescriptor[]);
            Assert.True(((ICollection<ColumnDescriptor>)list).IsReadOnly);
            Assert.Throws<NotSupportedException>(() => ((IList<ColumnDescriptor>)list).Clear());
            Assert.NotEmpty(list);
        }

        [Fact]
        public void A_descriptor_made_by_hand_takes_its_values_from_the_initializer()
        {
            var property = typeof(Parcel).GetProperty(nameof(Parcel.Label))!;

            var column = new ColumnDescriptor { Name = "Label", NameFormatted = "[Label]", Property = property, IsPartOfCompositeKey = true };
            var table = new TableDescriptor { Name = "Parcel", NameFormatted = "[Parcel]", Schema = "dbo", Columns = [column], Keys = [column] };

            Assert.True(column.IsPartOfCompositeKey);
            Assert.Same(column, Assert.Single(table.Columns));
            Assert.True(table.IsKey(column));
        }

        //A derived builder that reaches for the descriptor it is handed: it can only do so by casting.
        private sealed class MeddlingBuilder : TestProviderCommandBuilder
        {
            public int Refused { get; private set; }

            public override TextStatement GetCreateTableStatement(TableDescriptor table)
            {
                foreach (IReadOnlyList<ColumnDescriptor> list in new IReadOnlyList<ColumnDescriptor>[] { table.Columns, table.Keys })
                {
                    try
                    {
                        (list as List<ColumnDescriptor>)!.Clear();
                    }
                    catch (NullReferenceException)
                    {
                        Refused++;
                    }

                    try
                    {
                        ((IList<ColumnDescriptor>)list).Clear();
                    }
                    catch (NotSupportedException)
                    {
                        Refused++;
                    }
                }

                return base.GetCreateTableStatement(table);
            }
        }

        [Fact]
        public void A_builder_that_reaches_for_the_descriptor_it_receives_changes_no_later_statement()
        {
            var builder = new MeddlingBuilder();
            var before = builder.InsertStatement(typeof(Parcel)).Text;

            var created = builder.CreateTableStatement(typeof(Parcel)).Text;

            Assert.Equal(4, builder.Refused);
            Assert.Equal(before, builder.InsertStatement(typeof(Parcel)).Text);
            Assert.Equal(created, builder.CreateTableStatement(typeof(Parcel)).Text);
            Assert.Contains("Label", created, StringComparison.Ordinal);
        }
    }
}
