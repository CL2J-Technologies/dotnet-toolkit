using System.Globalization;
using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Descriptors;
using cl2j.Database.Tests;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    [Table("HostileRows")]
    public class HostileRow
    {
        [Column(Name = "row id]", IsKey = true)]
        public int Id { get; set; }

        [Column(Name = "a]b", Length = 50)]
        public string Bracket { get; set; } = string.Empty;

        [Column(Name = "a b")]
        public int Space { get; set; }

        [Column(Name = "a\"b")]
        public int Quote { get; set; }

        [Column(Name = "a'b")]
        public int Apostrophe { get; set; }

        [Column(Name = "a-b")]
        public int Dash { get; set; }

        [Column(Name = "a.b")]
        public int Dot { get; set; }

        [Column(Name = "a;b")]
        public int Semicolon { get; set; }

        [Column(Name = "a`b")]
        public int Backtick { get; set; }

        [Column(Name = "a_b")]
        public int Underscore { get; set; }

        [Column(Name = "x]; DROP TABLE y;--", Length = 50)]
        public string Statement { get; set; } = string.Empty;

        [Column(Name = "@a$ #1")]
        public int Markers { get; set; }

        [Column(Name = "Café", Length = 50)]
        public string Accented { get; set; } = string.Empty;

        [Column(Name = "1x")]
        public int Digit { get; set; }
    }

    public class HostileFilter
    {
        [Column(Name = "a]b", Length = 50)]
        public string Bracket { get; set; } = string.Empty;

        [Column(Name = "a b")]
        public int Space { get; set; }

        [Column(Name = "a\"b")]
        public int Quote { get; set; }

        [Column(Name = "a'b")]
        public int Apostrophe { get; set; }

        [Column(Name = "a-b")]
        public int Dash { get; set; }

        [Column(Name = "a.b")]
        public int Dot { get; set; }

        [Column(Name = "a;b")]
        public int Semicolon { get; set; }

        [Column(Name = "a`b")]
        public int Backtick { get; set; }

        [Column(Name = "a_b")]
        public int Underscore { get; set; }
    }

    /// <summary>
    ///     Every operation on a table whose column names are not valid parameter names, directly and
    ///     through a view, with the generated readers. See issue #170.
    /// </summary>
    public abstract class HostileColumnTestsBase(IDatabaseFixture fixture) : IAsyncLifetime
    {
        private const string Copy = "Hostile]Copy";

        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        public async ValueTask InitializeAsync() => await Drop();

        public async ValueTask DisposeAsync()
        {
            await Drop();
            GC.SuppressFinalize(this);
        }

        private async Task Drop()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<HostileRow>().DropTableIfExists();
            await session.Table<HostileRow>(Copy).DropTableIfExists(Cancel);
        }

        private static HostileRow Row(int seed) => new()
        {
            Bracket = "b" + seed.ToString(CultureInfo.InvariantCulture),
            Space = seed,
            Quote = seed + 1,
            Apostrophe = seed + 2,
            Dash = seed + 3,
            Dot = seed + 4,
            Semicolon = seed + 5,
            Backtick = seed + 6,
            Underscore = seed + 7,
            Statement = "s" + seed.ToString(CultureInfo.InvariantCulture),
            Markers = seed + 8,
            Accented = "é" + seed.ToString(CultureInfo.InvariantCulture),
            Digit = seed + 9
        };

        private static HostileFilter Filter(HostileRow row) => new()
        {
            Bracket = row.Bracket,
            Space = row.Space,
            Quote = row.Quote,
            Apostrophe = row.Apostrophe,
            Dash = row.Dash,
            Dot = row.Dot,
            Semicolon = row.Semicolon,
            Backtick = row.Backtick,
            Underscore = row.Underscore
        };

        private static void Same(HostileRow expected, HostileRow? actual)
        {
            Assert.NotNull(actual);
            Assert.Equivalent(expected, actual, strict: true);
        }

        private static async Task<List<T>> Read<T>(IAsyncEnumerable<T> rows)
        {
            var list = new List<T>();
            await foreach (var row in rows)
                list.Add(row);
            return list;
        }

        [Fact]
        [Exercises("IDatabaseTable`1.BulkInsert(IEnumerable`1, CancellationToken)")]
        [Exercises("IDatabaseTable`1.Delete(T, CancellationToken)")]
        [Exercises("IDatabaseTable`1.DeleteKey(Object, CancellationToken)")]
        [Exercises("IDatabaseTable`1.Query(Object, CancellationToken)")]
        [Exercises("IDatabaseSession.Query<T>(String, Object, CancellationToken)")]
        [Exercises("IDatabaseTable`1.QueryKeys(IEnumerable`1, CancellationToken)")]
        [Exercises("IDatabaseTable`1.QuerySingle(Object, CancellationToken)")]
        [Exercises("IDatabaseTable`1.QueryStream(Object, CancellationToken)")]
        [Exercises("IDatabaseTable`1.Update(T, CancellationToken)")]
        [Exercises("IDatabaseTable`1.UpdateColumn<TValue>(T, String, TValue, CancellationToken)")]
        public async Task Every_operation_works_on_hostile_column_names()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await session.Table<HostileRow>().CreateTable();

            var first = Row(100);
            await session.Table<HostileRow>().Insert(first, Cancel);
            Assert.True(first.Id > 0);
            await session.Table<HostileRow>().BulkInsert([Row(200), Row(300)], Cancel);
            var bulk = (await session.Table<HostileRow>().Query()).Single(r => r.Space == 200);
            var expected = Row(200);
            expected.Id = bulk.Id;
            Same(expected, bulk);

            first.Bracket = "changed";
            first.Dot = 1000;
            Assert.Equal(1, Convert.ToInt32(await session.Table<HostileRow>().Update(first, Cancel), CultureInfo.InvariantCulture));
            await session.Table<HostileRow>().UpdateColumn(first, "a]b", "column", Cancel);
            first.Bracket = "column";
            await session.Table<HostileRow>().UpdateColumn(first, "x]; DROP TABLE y;--", "statement", Cancel);
            first.Statement = "statement";

            Same(first, await session.Table<HostileRow>().QueryKey(first.Id));
            Same(first, await session.Table<HostileRow>().QuerySingle((object)Filter(first), Cancel));
            Same(first, Assert.Single(await session.Table<HostileRow>().Query((object)Filter(first), Cancel)));
            Same(first, Assert.Single(await Read(session.Table<HostileRow>().QueryStream((object)Filter(first), Cancel))));
            Assert.Equal(2, (await session.Table<HostileRow>().QueryKeys([first.Id, bulk.Id], Cancel)).Count);

            //A parameter object of raw SQL is bound whole, whatever its other columns are named.
            var accented = fixture.CommandBuilder.DatabaseFormatter.FormatColumnName("Café");
            var sql = await session.Table<HostileRow>().BuildSelectStatement($"WHERE {accented} = @Café");
            Same(first, Assert.Single(await session.Query<HostileRow>(sql, first, Cancel)));

            Assert.Equal(1, Convert.ToInt32(await session.Table<HostileRow>().Delete(bulk, Cancel), CultureInfo.InvariantCulture));
            Assert.Equal(1, Convert.ToInt32(await session.Table<HostileRow>().DeleteKey(first.Id, Cancel), CultureInfo.InvariantCulture));
            Assert.Equal(300, Assert.Single(await session.Table<HostileRow>().Query()).Space);

            await session.Table<HostileRow>().DropTable();
            Assert.False(await session.Table<HostileRow>().TableExists());
        }

        //The rule of a provider says which names its driver reads. Here the server is asked, with
        //every character of the Basic Multilingual Plane, first in a name and further in it.
        [Fact]
        public async Task Every_column_name_kept_for_a_parameter_is_read_by_the_server()
        {
            await using var connection = await fixture.OpenAsync();
            var formatter = fixture.CommandBuilder.DatabaseFormatter;
            var characters = Enumerable.Range(1, char.MaxValue).Select(i => (char)i).Where(c => !char.IsSurrogate(c));
            var kept = 0;

            foreach (var chunk in characters.Chunk(64))
            {
                var columns = chunk.SelectMany(c => new[] { $"x{c}x{(int)c:X4}", $"{c}x{(int)c:X4}" }).ToArray();
                var names = TableDescriptorFactory.Create(NamedColumn.Type(columns), formatter).Columns
                    .Where(c => c.ParameterName == c.Name)
                    .Select(c => c.ParameterName)
                    .ToList();
                if (names.Count == 0)
                    continue;

                await using var command = connection.CreateCommand();
                command.CommandText = "SELECT " + string.Join(",", names.Select(formatter.FormatParameterName));
                for (var i = 0; i < names.Count; ++i)
                {
                    var parameter = command.CreateParameter();
                    parameter.ParameterName = names[i];
                    parameter.Value = i;
                    command.Parameters.Add(parameter);
                }

                await using var reader = await command.ExecuteReaderAsync(Cancel);
                Assert.True(await reader.ReadAsync(Cancel));
                for (var i = 0; i < names.Count; ++i)
                    Assert.Equal(i, Convert.ToInt32(reader.GetValue(i), CultureInfo.InvariantCulture));

                kept += names.Count;
            }

            //A rule that replaced everything would read nothing and pass.
            Assert.True(kept > 40_000, $"Only {kept} names were kept.");
        }

        [Fact]
        public async Task Every_operation_works_on_hostile_column_names_through_a_view()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            var view = session.Table<HostileRow>(Copy);
            await view.CreateTable(Cancel);

            var first = Row(100);
            await view.Insert(first, Cancel);
            Assert.True(first.Id > 0);
            await view.BulkInsert([Row(200), Row(300)], Cancel);
            var bulk = (await view.Query(Cancel)).Single(r => r.Space == 200);

            first.Dash = 1000;
            await view.Update(first, Cancel);
            await view.UpdateColumn(first, "a b", 1001, Cancel);
            first.Space = 1001;

            Same(first, await view.QueryKey(first.Id, Cancel));
            Same(first, await view.QuerySingle(Filter(first), Cancel));
            Same(first, Assert.Single(await view.Query(Filter(first), Cancel)));
            Same(first, Assert.Single(await Read(view.QueryStream(Filter(first), Cancel))));
            Assert.True(await view.Exists(Filter(first), Cancel));
            Assert.Equal(2, (await view.QueryKeys([first.Id, bulk.Id], Cancel)).Count);

            await view.Delete(bulk, Cancel);
            await view.DeleteKey(first.Id, Cancel);
            Assert.Equal(300, Assert.Single(await view.Query(Cancel)).Space);
        }
    }
}
