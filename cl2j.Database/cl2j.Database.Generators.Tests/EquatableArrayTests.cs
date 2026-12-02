using System.Collections;
using Xunit;

namespace cl2j.Database.Generators.Tests
{
    /// <summary>
    ///     The incremental pipeline decides whether to rewrite a reader by comparing models, and a model
    ///     holds its columns in this array. Compared by reference, every build would rewrite every reader.
    /// </summary>
    public class EquatableArrayTests
    {
        private static EquatableArray<ColumnModel> Columns(params string[] names)
            => new([.. names.Select(n => new ColumnModel(n, n, $"var v = {n};"))]);

        [Fact]
        public void Two_arrays_with_equal_elements_are_equal_and_hash_alike()
        {
            var a = Columns("Id", "Name");
            var b = Columns("Id", "Name");

            Assert.True(a.Equals(b));
            Assert.True(a.Equals((object)b));
            Assert.Equal(a.GetHashCode(), b.GetHashCode());
            Assert.Equal(new EntityModel("global::T", "T", "1|", a), new EntityModel("global::T", "T", "1|", b));
        }

        [Fact]
        public void A_different_element_or_another_type_is_not_equal()
        {
            Assert.False(Columns("Id", "Name").Equals(Columns("Id", "Label")));
            Assert.False(Columns("Id").Equals("Id"));
        }

        [Fact]
        public void A_default_array_is_empty()
        {
            var empty = default(EquatableArray<ColumnModel>);

            Assert.Equal(0, empty.Length);
            Assert.Empty(empty);
            Assert.False(((IEnumerable)empty).GetEnumerator().MoveNext());
            Assert.True(empty.Equals(Columns()));
        }
    }
}
