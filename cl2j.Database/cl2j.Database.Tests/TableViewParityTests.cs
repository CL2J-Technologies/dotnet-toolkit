using System.Data.Common;
using System.Reflection;
using System.Runtime.CompilerServices;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     A table that could not be changed for some operation would be no use. Whatever the library
    ///     offers on a <see cref="DbConnection"/> about the table of a type, a
    ///     <see cref="DatabaseTable{T}"/> offers too. See issue #152.
    /// </summary>
    public class TableViewParityTests
    {
        //What runs the caller's own SQL, which no view rewrites.
        private static readonly string[] RawSql =
        [
            "Execute(String, Object)",
            "Query(String, Object)",
            "QueryStream(String, Object)",
            "QuerySingle(String, Object)",
        ];

        //What names no table.
        private static readonly string[] NotAboutATable =
        [
            "GetDatabaseOptions()",
            "Table()",
            "Table(String, String)",
        ];

        //The shape of an operation: what the caller passes, once the connection, the type, the
        //transaction and the token are set aside, all of which a view carries or takes last.
        private static string Shape(string name, IEnumerable<ParameterInfo> parameters)
            => $"{name}({string.Join(", ", parameters
                .Select(p => p.ParameterType)
                .Where(t => t != typeof(Type) && t != typeof(DbTransaction) && t != typeof(CancellationToken))
                .Select(TypeName))})";

        private static string TypeName(Type type)
            => type.IsGenericParameter ? "T"
                : type.IsGenericType ? $"{type.Name.Split('`')[0]}<{string.Join(", ", type.GetGenericArguments().Select(TypeName))}>"
                : type.Name;

        private static IEnumerable<MethodInfo> ConnectionOperations()
            => typeof(ConnectionExtensions).Assembly.GetExportedTypes()
                .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static))
                .Where(m => m.IsDefined(typeof(ExtensionAttribute), false) && m.GetParameters()[0].ParameterType == typeof(DbConnection));

        [Fact]
        public void Every_table_operation_of_a_connection_has_its_counterpart_on_a_view()
        {
            var view = typeof(DatabaseTable<>).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Select(m => Shape(m.Name, m.GetParameters()))
                .ToHashSet();

            var missing = ConnectionOperations()
                .Select(m => Shape(m.Name, m.GetParameters().Skip(1)))
                .Distinct()
                .Except(RawSql)
                .Except(NotAboutATable)
                .Where(shape => !view.Contains(shape))
                .Order()
                .ToList();

            Assert.True(missing.Count == 0, "Missing on DatabaseTable<T>: " + string.Join("; ", missing));
        }

        //An exclusion that matches nothing would hide an operation added under that shape later.
        [Fact]
        public void Every_exclusion_names_an_operation_that_exists()
        {
            var shapes = ConnectionOperations().Select(m => Shape(m.Name, m.GetParameters().Skip(1))).ToHashSet();

            Assert.DoesNotContain(RawSql.Concat(NotAboutATable), shape => !shapes.Contains(shape));
        }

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
