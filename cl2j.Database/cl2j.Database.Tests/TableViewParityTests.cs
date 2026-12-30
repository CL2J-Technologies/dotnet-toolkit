using System.Data.Common;
using System.Reflection;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     What an <see cref="IDatabaseTable{T}"/> does not offer: the caller's own SQL, a transaction
    ///     (the session carries it), and a public implementation to build. See issue #152.
    /// </summary>
    public class TableViewParityTests
    {
        [Fact]
        public void A_view_offers_no_raw_sql_and_takes_no_transaction()
        {
            var methods = typeof(IDatabaseTable<>).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);

            Assert.DoesNotContain(methods, m => m.Name == "Execute");
            Assert.DoesNotContain(methods, m => m.GetParameters().Any(p => p.ParameterType == typeof(DbTransaction)));
            Assert.All(methods.Where(m => !m.IsSpecialName && m.DeclaringType!.Name.StartsWith("IDatabaseTable", StringComparison.Ordinal) && m.Name != "ToString"), m =>
            {
                var last = m.GetParameters()[^1];
                Assert.Equal(typeof(CancellationToken), last.ParameterType);
                //Upsert(item, token) requires its token: the call without one is the overload where
                //everything after the item is optional.
                Assert.True(last.IsOptional || methods.Any(other => other.Name == m.Name && other.GetParameters().Skip(1).All(p => p.IsOptional)
                    && other.GetParameters()[^1].ParameterType == typeof(CancellationToken)), m.Name);
            });
        }

        [Fact]
        public void A_view_is_made_by_the_library_only()
        {
            Assert.True(typeof(DatabaseTable<>).IsSealed);
            Assert.Empty(typeof(DatabaseTable<>).GetConstructors());
            Assert.False(typeof(DatabaseTable<>).IsVisible);
            Assert.DoesNotContain(typeof(IDatabaseTable<>).Assembly.GetExportedTypes(), t => t.Name.StartsWith("DatabaseTable", StringComparison.Ordinal));
        }

        [Fact]
        public void The_library_view_is_the_interface_and_adds_no_public_operation()
        {
            const BindingFlags Declared = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;
            var interfaceMembers = typeof(IDatabaseTable<>).GetMethods(Declared).Select(Signature).Order(StringComparer.Ordinal);
            var classMembers = typeof(DatabaseTable<>).GetMethods(Declared).Select(Signature).Order(StringComparer.Ordinal);

            Assert.Equal(interfaceMembers, classMembers);
            Assert.Contains(typeof(IDatabaseTable<>), typeof(DatabaseTable<>).GetInterfaces().Select(i => i.GetGenericTypeDefinition()));
        }

        private static string Signature(MethodInfo method)
            => $"{method.Name}({string.Join(", ", method.GetParameters().Select(p => p.ParameterType.Name))})";
    }
}
