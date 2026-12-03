using System.Data;
using System.Data.Common;
using cl2j.Database.DataAnnotations;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     Every <c>DbConnection</c> operation that reaches the server opens a closed connection
    ///     first. See issue #169.
    /// </summary>
    public class ClosedConnectionTests
    {
        //The overloads that take no token are operations of their own.
#pragma warning disable xUnit1051
        private static readonly Dictionary<string, Func<DbConnection, CancellationToken, Task>> Operations = new()
        {
            ["TableExists<T>()"] = (c, _) => c.TableExists<Parcel>(),
            ["TableExists(Type)"] = (c, t) => c.TableExists(typeof(Parcel), t),
            ["CreateTable<T>()"] = (c, _) => c.CreateTable<Parcel>(),
            ["CreateTable(Type)"] = (c, t) => c.CreateTable(typeof(Parcel), t),
            ["CreateTableIfRequired<T>()"] = (c, _) => c.CreateTableIfRequired<Parcel>(),
            ["DropTable<T>()"] = (c, _) => c.DropTable<Parcel>(),
            ["DropTable(Type)"] = (c, t) => c.DropTable(typeof(Parcel), t),
            ["DropTableIfExists<T>()"] = (c, _) => c.DropTableIfExists<Parcel>(),
            ["DropTableIfExists(Type)"] = (c, t) => c.DropTableIfExists(typeof(Parcel), t),
            ["NewKey<T>()"] = (c, _) => c.NewKey<ClosedKeyed>(),
            ["Insert(item)"] = (c, _) => c.Insert(NewParcel()),
            ["Insert<TIn, TOut>(item)"] = (c, _) => c.Insert<Parcel, long>(NewParcel()),
            ["Insert(item, token)"] = (c, t) => c.Insert(NewParcel(), t),
            ["BulkInsert(items)"] = (c, _) => c.BulkInsert([NewParcel()]),
            ["BulkInsert(items, token)"] = (c, t) => c.BulkInsert([NewParcel()], t),
            ["Update(item)"] = (c, _) => c.Update(NewParcel()),
            ["Update(item, token)"] = (c, t) => c.Update(NewParcel(), t),
            ["UpdateColumn(item)"] = (c, _) => c.UpdateColumn(NewParcel(), "Label", "other"),
            ["UpdateColumn(item, token)"] = (c, t) => c.UpdateColumn(NewParcel(), "Label", "other", t),
            ["Delete(item)"] = (c, _) => c.Delete(NewParcel()),
            ["Delete(item, token)"] = (c, t) => c.Delete(NewParcel(), t),
            ["DeleteKey(key)"] = (c, _) => c.DeleteKey<Parcel>(3),
            ["DeleteKey(key, token)"] = (c, t) => c.DeleteKey<Parcel>(3, t),
            ["Execute(sql)"] = (c, _) => c.Execute("SELECT 1"),
            ["Execute(sql, token)"] = (c, t) => c.Execute("SELECT 1", null, t),
            ["Query(example)"] = (c, _) => c.Query<Parcel>((object?)null),
            ["Query(example, token)"] = (c, t) => c.Query<Parcel>(new { Label = "a" }, t),
            ["Query(sql)"] = (c, _) => c.Query<Parcel>("SELECT 1", null),
            ["Query(sql, token)"] = (c, t) => c.Query<Parcel>("SELECT 1", null, t),
            ["QueryStream(example)"] = (c, _) => Drain(c.QueryStream<Parcel>((object?)null)),
            ["QueryStream(example, token)"] = (c, t) => Drain(c.QueryStream<Parcel>(new { Label = "a" }, t)),
            ["QueryStream(sql)"] = (c, _) => Drain(c.QueryStream<Parcel>("SELECT 1", null)),
            ["QueryStream(sql, token)"] = (c, t) => Drain(c.QueryStream<Parcel>("SELECT 1", null, t)),
            ["QuerySingle(sql)"] = (c, _) => c.QuerySingle<Parcel>("SELECT 1", null),
            ["QuerySingle(sql, token)"] = (c, t) => c.QuerySingle<Parcel>("SELECT 1", null, t),
            ["QuerySingle(example)"] = (c, _) => c.QuerySingle<Parcel>((object)new { Label = "a" }),
            ["QuerySingle(example, token)"] = (c, t) => c.QuerySingle<Parcel>((object)new { Label = "a" }, t),
            ["QueryKey(key)"] = (c, _) => c.QueryKey<Parcel>(3),
            ["QueryKey(key, token)"] = (c, t) => c.QueryKey<Parcel>(3, t),
            ["QueryKeys(keys)"] = (c, _) => c.QueryKeys<Parcel>([1, 2]),
            ["QueryKeys(keys, token)"] = (c, t) => c.QueryKeys<Parcel>([1, 2], t),
        };
#pragma warning restore xUnit1051

        public static TheoryData<string> OperationNames => [.. Operations.Keys];

        private static Parcel NewParcel() => new() { Id = 3, Label = "a" };

        private static async Task Drain<T>(IAsyncEnumerable<T> rows)
        {
            await foreach (var _ in rows)
            {
            }
        }

        [Theory]
        [MemberData(nameof(OperationNames))]
        public async Task An_operation_opens_a_closed_connection(string operation)
        {
            var database = new RecordingDatabase(new TestProviderCommandBuilder())
            {
                //A table that is not there for the operation that only creates a missing one.
                Configure = c => c.ScalarResult = operation.StartsWith("CreateTableIfRequired", StringComparison.Ordinal) ? null : 1
            };
            var connection = database.Open();
            connection.Close();
            Assert.Equal(ConnectionState.Closed, connection.State);

            await Operations[operation](connection, TestContext.Current.CancellationToken);

            Assert.Equal(ConnectionState.Open, connection.State);
        }

        //A new operation has to be added above. BuildSelectStatement asks the server nothing.
        [Fact]
        public void Every_operation_of_a_connection_is_listed()
        {
            var declared = typeof(ConnectionExtensions).GetMethods()
                .Where(m => m.IsStatic && m.GetParameters().FirstOrDefault()?.ParameterType == typeof(DbConnection))
                .Select(m => m.Name)
                .Except(["BuildSelectStatement"])
                .Distinct()
                .Order(StringComparer.Ordinal);

            var listed = Operations.Keys
                .Select(k => k[..k.IndexOfAny(['<', '('])])
                .Distinct()
                .Order(StringComparer.Ordinal);

            Assert.Equal(declared, listed);
        }

        [Table("ClosedKeyed")]
        private sealed class ClosedKeyed
        {
            [Column(Key = KeyType.SelfGeneratedKey, Length = 40)]
            public string Id { get; set; } = string.Empty;
        }
    }
}
