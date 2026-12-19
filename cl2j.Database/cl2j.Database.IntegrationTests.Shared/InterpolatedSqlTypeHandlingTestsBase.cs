using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;
using cl2j.Database.Keys;
using cl2j.Database.TypeHandlers;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     A <c>Sql(...)</c> hole binds as a property of an anonymous parameter object of the same
    ///     type does, on a server: the same handler, prepared the same way, the same stored value. The
    ///     handler is the one the database registered or its type mapper serves, whichever the
    ///     property would get.
    ///
    ///     <para>
    ///     Each test writes the value twice into one table, once as a property of a parameter object
    ///     of raw SQL and once as a hole, then reads both rows back as the server holds them.
    ///     </para>
    /// </summary>
    public abstract class InterpolatedSqlTypeHandlingTestsBase(IDatabaseFixture fixture)
    {
        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        [Fact]
        public async Task A_hole_is_prepared_by_the_handler_of_its_type_as_a_property_of_a_parameter_object_is()
        {
            var handler = new ShoutHandler();
            await using var provider = Build(b => b.AddTypeHandler(handler));
            var database = provider.GetRequiredService<IDatabase>();
            await using var table = await Created<SqlShouted>(database);
            var value = new SqlShout("quiet");

            await database.Execute("INSERT INTO sql_shouted (id, shout) VALUES (@id, @shout)", new { id = "property", shout = value });
            var preparedForTheProperty = handler.Prepared.Count;
            await database.Sql($"INSERT INTO sql_shouted (id, shout) VALUES ({"hole"}, {value})").Execute(Cancel);

            //The handler upper-cases what it prepares: a value that was not prepared stays as it was.
            Assert.Equal([("hole", "QUIET"), ("property", "QUIET")], await Stored(database, "SELECT id, shout AS held FROM sql_shouted ORDER BY id"));
            Assert.Equal(1, preparedForTheProperty);
            Assert.Equal(2, handler.Prepared.Count);
            Assert.Equal(handler.Prepared[0], handler.Prepared[1]);
        }

        [Fact]
        public async Task A_hole_of_a_type_only_the_type_mapper_serves_is_stored_as_a_property_of_a_parameter_object_is()
        {
            await using var provider = Build(b => b.UseTypeMapper(ours => new TagMapper(ours)));
            var database = provider.GetRequiredService<IDatabase>();
            await using var table = await Created<SqlTagged>(database);
            var value = new SqlTag("urgent");

            await database.Execute("INSERT INTO sql_tagged (id, tag) VALUES (@id, @tag)", new { id = "property", tag = value });
            await database.Sql($"INSERT INTO sql_tagged (id, tag) VALUES ({"hole"}, {value})").Execute(Cancel);

            Assert.Equal([("hole", "tag:urgent"), ("property", "tag:urgent")], await Stored(database, "SELECT id, tag AS held FROM sql_tagged ORDER BY id"));
        }

        [Fact]
        public async Task A_hole_of_a_type_only_the_type_mapper_serves_is_compared_as_the_stored_value_is()
        {
            await using var provider = Build(b => b.UseTypeMapper(ours => new TagMapper(ours)));
            var database = provider.GetRequiredService<IDatabase>();
            await using var table = await Created<SqlTagged>(database);
            await database.Execute("INSERT INTO sql_tagged (id, tag) VALUES (@id, @tag)", new { id = "a", tag = new SqlTag("urgent") });
            await database.Execute("INSERT INTO sql_tagged (id, tag) VALUES (@id, @tag)", new { id = "b", tag = new SqlTag("later") });
            var wanted = new SqlTag("later");

            var found = await database.Sql($"SELECT id, tag AS held FROM sql_tagged WHERE tag = {wanted}").Query<SqlStoredRow>(Cancel);

            Assert.Equal([("b", "tag:later")], found.Select(row => (row.Id, row.Held)));
        }

        private ServiceProvider Build(Action<IDatabaseBuilder> configure)
        {
            var services = new ServiceCollection();
            configure(fixture.AddDatabase(services, null, o => o.ConnectionString = fixture.ConnectionString));
            return services.BuildServiceProvider();
        }

        private static async Task<TableScope<T>> Created<T>(IDatabase database)
            where T : class
        {
            await database.Table<T>().DropTableIfExists(Cancel);
            await database.Table<T>().CreateTable(Cancel);
            return new TableScope<T>(database);
        }

        //What the column holds, past every handler.
        private static async Task<List<(string Id, string? Stored)>> Stored(IDatabase database, string sql)
            => [.. (await database.Query<SqlStoredRow>(sql)).Select(row => (row.Id, row.Held))];

        private sealed class TableScope<T>(IDatabase database) : IAsyncDisposable
            where T : class
        {
            public async ValueTask DisposeAsync() => await database.Table<T>().DropTableIfExists(CancellationToken.None);
        }

        /// <summary>Upper-cases the text it prepares, and keeps the column it was handed, so that a test can tell it was called.</summary>
        private sealed class ShoutHandler : TypeHandler<SqlShout, string>
        {
            public List<Type> Prepared { get; } = [];

            public override string ToStored(SqlShout value) => value.Text;

            public override SqlShout FromStored(string value) => new(value);

            public override void PrepareParameter(System.Data.Common.DbParameter parameter, ColumnDescriptor column)
            {
                Prepared.Add(column.Property.PropertyType);
                if (parameter.Value is string text)
                    parameter.Value = text.ToUpperInvariant();
            }
        }

        private sealed class TagHandler : TypeHandler<SqlTag, string>
        {
            public override string ToStored(SqlTag value) => "tag:" + value.Text;

            public override SqlTag FromStored(string value) => new(value["tag:".Length..]);
        }

        /// <summary>Serves <see cref="SqlTag"/> by type, as a type mapper that does not register its handlers does.</summary>
        private sealed class TagMapper(TypeMapper inner) : DelegatingTypeMapper(inner)
        {
            private readonly TagHandler handler = new();

            public override TypeHandler? GetHandler(ColumnDescriptor column)
                => (Nullable.GetUnderlyingType(column.Property.PropertyType) ?? column.Property.PropertyType) == typeof(SqlTag) ? handler : base.GetHandler(column);
        }
    }

    /// <summary>A type with a handler that prepares its parameters.</summary>
    public sealed record SqlShout(string Text);

    /// <summary>A type no handler is registered for: only a type mapper serves it.</summary>
    public sealed record SqlTag(string Text);

    [Table("sql_shouted")]
    public sealed class SqlShouted
    {
        [Column(Name = "id", KeySource = KeySource.Caller, Length = 20)]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "shout", Length = 100)]
        public SqlShout? Shout { get; set; }
    }

    [Table("sql_tagged")]
    public sealed class SqlTagged
    {
        [Column(Name = "id", KeySource = KeySource.Caller, Length = 20)]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "tag", Length = 100)]
        public SqlTag? Tag { get; set; }
    }

    /// <summary>A row read as the server holds it, with no handler.</summary>
    public sealed class SqlStoredRow
    {
        public string Id { get; set; } = string.Empty;

        public string? Held { get; set; }
    }
}
