using System.Data.Common;
using System.Reflection;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     What a <see cref="DatabaseTable{T}"/> does not offer: the caller's own SQL, a transaction
    ///     (the session carries it), and a public constructor. See issue #152.
    /// </summary>
    public class TableViewParityTests
    {
        [Fact]
        public void A_view_offers_no_raw_sql_and_takes_no_transaction()
        {
            var methods = typeof(DatabaseTable<>).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);

            Assert.DoesNotContain(methods, m => m.Name == "Execute");
            Assert.DoesNotContain(methods, m => m.GetParameters().Any(p => p.ParameterType == typeof(DbTransaction)));
            Assert.All(methods.Where(m => !m.IsSpecialName && m.DeclaringType!.Name.StartsWith("DatabaseTable", StringComparison.Ordinal) && m.Name != "ToString"), m =>
            {
                var last = m.GetParameters()[^1];
                Assert.Equal(typeof(CancellationToken), last.ParameterType);
                Assert.True(last.IsOptional, m.Name);
            });
        }

        [Fact]
        public void A_view_is_made_by_the_library_only()
        {
            Assert.True(typeof(DatabaseTable<>).IsSealed);
            Assert.Empty(typeof(DatabaseTable<>).GetConstructors());
        }
    }
}
