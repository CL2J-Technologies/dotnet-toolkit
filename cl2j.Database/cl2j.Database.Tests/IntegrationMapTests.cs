extern alias SharedSuite;

using System.Reflection;
using cl2j.Database.Databases;
using Xunit;
using ExercisesAttribute = SharedSuite::cl2j.Database.IntegrationTests.ExercisesAttribute;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     Every public member that reaches a database has at least one test in the shared integration
    ///     suite, which runs on SQL Server, MySQL and PostgreSQL. The link is the <c>[Exercises]</c>
    ///     attribute on the test; this class checks it in both directions.
    ///
    ///     <para>
    ///     In scope: the public methods declared on <c>ConnectionExtensions</c>,
    ///     <c>DatabaseTableExtensions</c>, <c>IDatabase</c> and <c>DatabaseTable&lt;T&gt;</c> that return
    ///     <c>Task</c>, <c>Task&lt;&gt;</c>, <c>ValueTask</c>, <c>ValueTask&lt;&gt;</c> or
    ///     <c>IAsyncEnumerable&lt;&gt;</c>. The key format is described on <c>ExercisesAttribute</c>.
    ///     </para>
    ///
    ///     <para>
    ///     The shared suite is referenced under an alias: it compiles some of the same source files as
    ///     this project (the type matrix entities, the domain types), and the alias keeps its copies
    ///     out of this project's namespaces.
    ///     </para>
    /// </summary>
    public class IntegrationMapTests
    {
        private static readonly Type[] DatabaseTypes =
        [
            typeof(ConnectionExtensions),
            typeof(DatabaseTableExtensions),
            typeof(IDatabase),
            typeof(DatabaseTable<>),
            typeof(IDatabaseSession),
            typeof(SqlStatement),
        ];

        private static readonly Type[] AsyncReturnTypes =
        [
            typeof(Task<>),
            typeof(ValueTask<>),
            typeof(IAsyncEnumerable<>),
        ];

        [Fact]
        public void Every_database_member_has_a_shared_integration_test()
        {
            var exercised = ExercisedKeys().ToHashSet(StringComparer.Ordinal);

            var uncovered = MemberKeys().Where(key => !exercised.Contains(key)).ToList();

            Assert.True(uncovered.Count == 0,
                $"{uncovered.Count} database members have no [Exercises] test in the shared integration suite:\n"
                + string.Join("\n", uncovered.Select(key => $"[Exercises(\"{key}\")]")));
        }

        [Fact]
        public void Every_exercises_key_names_a_real_member()
        {
            var members = MemberKeys().ToHashSet(StringComparer.Ordinal);

            var unknown = ExercisedKeys().Distinct(StringComparer.Ordinal).Where(key => !members.Contains(key)).Order(StringComparer.Ordinal).ToList();

            Assert.True(unknown.Count == 0,
                $"{unknown.Count} [Exercises] keys name no database member in scope:\n" + string.Join("\n", unknown));
        }

        //The guard behind Review Focus 2: two overloads sharing a key could be covered by one test
        //written for the other.
        [Fact]
        public void Every_member_in_scope_has_a_key_of_its_own()
        {
            var keys = MemberKeys();

            Assert.Equal(keys.Count, keys.Distinct(StringComparer.Ordinal).Count());
        }

        [Fact]
        public void A_key_carries_the_generic_parameters_and_the_parameter_types()
        {
            var keys = MemberKeys();

            Assert.Contains("ConnectionExtensions.Query<T>(DbConnection, String, Object, CancellationToken, DbTransaction)", keys);
            Assert.Contains("ConnectionExtensions.Insert<TIn>(DbConnection, TIn)", keys);
            Assert.Contains("ConnectionExtensions.Insert<TIn, TOut>(DbConnection, TIn)", keys);
            Assert.Contains("ConnectionExtensions.QueryKeys<T>(DbConnection, IEnumerable`1)", keys);
            Assert.Contains("ConnectionExtensions.TableExists(DbConnection, Type, CancellationToken, DbTransaction)", keys);
            Assert.Contains("DatabaseTable`1.Insert(T, CancellationToken)", keys);
            Assert.Contains("DatabaseTable`1.QueryStream(Object, CancellationToken)", keys);
            Assert.Contains("IDatabase.QueryStream<T>(CancellationToken)", keys);
        }

        [Fact]
        public void A_member_that_does_not_return_a_task_is_out_of_scope()
        {
            var keys = MemberKeys();

            //DatabaseTableExtensions only builds tables, it reaches no database itself.
            Assert.DoesNotContain(keys, key => key.StartsWith("DatabaseTableExtensions.", StringComparison.Ordinal));
            //The private helper behind IDatabase's default QueryStream methods.
            Assert.DoesNotContain(keys, key => key.StartsWith("IDatabase.Buffered", StringComparison.Ordinal));
        }

        private static List<string> MemberKeys()
            => DatabaseTypes
                .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
                .Where(method => !method.IsSpecialName && ReturnsAsync(method.ReturnType))
                .Select(Key)
                .Order(StringComparer.Ordinal)
                .ToList();

        private static IEnumerable<string> ExercisedKeys()
            => typeof(ExercisesAttribute).Assembly.GetTypes()
                .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
                .SelectMany(method => method.GetCustomAttributes<ExercisesAttribute>())
                .Select(attribute => attribute.Member);

        private static bool ReturnsAsync(Type type)
            => type == typeof(Task)
               || type == typeof(ValueTask)
               || (type.IsGenericType && AsyncReturnTypes.Contains(type.GetGenericTypeDefinition()));

        private static string Key(MethodInfo method)
        {
            var generics = method.IsGenericMethodDefinition
                ? "<" + string.Join(", ", method.GetGenericArguments().Select(argument => argument.Name)) + ">"
                : "";
            var parameters = string.Join(", ", method.GetParameters().Select(parameter => parameter.ParameterType.Name));
            return $"{method.DeclaringType!.Name}.{method.Name}{generics}({parameters})";
        }
    }
}
