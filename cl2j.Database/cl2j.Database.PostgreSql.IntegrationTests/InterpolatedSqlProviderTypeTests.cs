using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;
using cl2j.Database.Keys;
using cl2j.Database.TypeHandlers;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NpgsqlTypes;
using Xunit;

namespace cl2j.Database.PostgreSql.IntegrationTests
{
    /// <summary>
    ///     A hole of <c>Sql(...)</c> whose handler types its parameter for PostgreSQL: a <c>jsonb</c>
    ///     column takes it as it takes the property of a parameter object, with no cast in the text.
    /// </summary>
    [Collection(PostgreSqlGroup.Name)]
    public class InterpolatedSqlProviderTypeTests(PostgreSqlFixture fixture) : IAsyncLifetime
    {
        private ServiceProvider provider = null!;
        private IDatabase database = null!;

        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        public async ValueTask InitializeAsync()
        {
            var services = new ServiceCollection();
            services.AddPostgreSqlDatabase(o => o.ConnectionString = fixture.ConnectionString)
                .AddTypeHandler(new JsonbHandler());
            provider = services.BuildServiceProvider();
            database = provider.GetRequiredService<IDatabase>();

            await database.Table<Memo>().DropTableIfExists(Cancel);
            await database.Table<Memo>().CreateTable(Cancel);
        }

        public async ValueTask DisposeAsync()
        {
            await database.Table<Memo>().DropTableIfExists(CancellationToken.None);
            await provider.DisposeAsync();
            GC.SuppressFinalize(this);
        }

        [Fact]
        public async Task A_hole_of_a_type_whose_handler_sets_jsonb_is_written_as_the_property_of_a_parameter_object_is()
        {
            var document = new JsonDocumentText("{\"theme\": \"dark\"}");

            await database.Execute("INSERT INTO memos (id, body) VALUES (@id, @body)", new { id = "property", body = document }, TestContext.Current.CancellationToken);
            await database.Sql($"INSERT INTO memos (id, body) VALUES ({"hole"}, {document})").Execute(Cancel);

            var rows = await database.Query<HeldRow>("SELECT id, body::text AS held FROM memos ORDER BY id", null, TestContext.Current.CancellationToken);
            Assert.Equal([("hole", "{\"theme\": \"dark\"}"), ("property", "{\"theme\": \"dark\"}")], rows.Select(row => (row.Id, row.Held)));
        }

        [Fact]
        public async Task A_null_hole_of_a_type_whose_handler_sets_jsonb_is_written_as_a_null()
        {
            JsonDocumentText? none = null;

            await database.Sql($"INSERT INTO memos (id, body) VALUES ({"hole"}, {none})").Execute(Cancel);

            Assert.Null(Assert.Single(await database.Query<HeldRow>("SELECT id, body::text AS held FROM memos", null, TestContext.Current.CancellationToken)).Held);
        }

        [Fact]
        public async Task A_hole_of_a_type_whose_handler_sets_jsonb_is_compared_with_a_jsonb_column()
        {
            await database.Execute("INSERT INTO memos (id, body) VALUES (@id, @body)", new { id = "a", body = new JsonDocumentText("{\"n\": 1}") }, TestContext.Current.CancellationToken);
            await database.Execute("INSERT INTO memos (id, body) VALUES (@id, @body)", new { id = "b", body = new JsonDocumentText("{\"n\": 2}") }, TestContext.Current.CancellationToken);
            var wanted = new JsonDocumentText("{\"n\": 2}");

            var rows = await database.Sql($"SELECT id, body::text AS held FROM memos WHERE body = {wanted}").Query<HeldRow>(Cancel);

            Assert.Equal("b", Assert.Single(rows).Id);
        }

        private readonly record struct JsonDocumentText(string Json);

        [Table("memos")]
        private sealed class Memo
        {
            [Column(Name = "id", KeySource = KeySource.Caller, Length = 20)]
            public string Id { get; set; } = string.Empty;

            [Column(Name = "body")]
            public JsonDocumentText? Body { get; set; }
        }

        private sealed class HeldRow
        {
            public string Id { get; set; } = string.Empty;

            public string? Held { get; set; }
        }

        //The server does not take text where it expects jsonb, so the parameter says what it is.
        private sealed class JsonbHandler : TypeHandler<JsonDocumentText, string>
        {
            public override string ToStored(JsonDocumentText value) => value.Json;

            public override JsonDocumentText FromStored(string value) => new(value);

            public override string? GetColumnType(ColumnDescriptor column) => "jsonb";

            public override void PrepareParameter(System.Data.Common.DbParameter parameter, ColumnDescriptor column)
                => ((NpgsqlParameter)parameter).NpgsqlDbType = NpgsqlDbType.Jsonb;
        }
    }
}
