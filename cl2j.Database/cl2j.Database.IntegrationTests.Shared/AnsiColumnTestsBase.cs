using System.Data;
using System.Data.Common;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;
using cl2j.Database.TypeHandlers;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     A column that is not a key and is declared <c>varchar</c> (issue #241): the filter of its
    ///     table view sends a <c>varchar</c> parameter, and writing through it loses nothing that the
    ///     server's own conversion of an <c>nvarchar</c> value would keep. The plan it changes on SQL
    ///     Server is proved by <c>ParameterTypingPlanTests</c>.
    /// </summary>
    public abstract class AnsiColumnTestsBase(IDatabaseFixture fixture) : IAsyncLifetime
    {
        private readonly RecordingHandler handler = new();
        private ServiceProvider provider = null!;
        private IDatabase database = null!;

        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        public async ValueTask InitializeAsync()
        {
            var services = new ServiceCollection();
            //A handler sees each parameter of its columns once the library and the provider are done
            //with it, which is what the declaration tests read.
            fixture.AddDatabase(services, null, o => o.ConnectionString = fixture.ConnectionString).AddTypeHandler(handler);
            provider = services.BuildServiceProvider();
            database = provider.GetRequiredService<IDatabase>();

            await database.Table<LinkedRow>().DropTableIfExists(Cancel);
            await database.Table<LinkedRow>().CreateTable(Cancel);
        }

        public async ValueTask DisposeAsync()
        {
            await database.Table<LinkedRow>().DropTableIfExists(CancellationToken.None);
            await provider.DisposeAsync();
            GC.SuppressFinalize(this);
        }

        [Fact]
        public async Task A_filter_on_a_varchar_column_sends_a_varchar_parameter()
        {
            var view = database.Table<LinkedRow>();
            await view.Insert(new LinkedRow { Id = "a", LinkId = "link-1" }, Cancel);

            handler.Seen.Clear();
            Assert.Single(await view.Query(new { LinkId = "link-1" }, Cancel));
            Assert.NotNull(await view.QuerySingle(new { LinkId = "link-1" }, Cancel));
            Assert.True(await view.Exists(new { LinkId = "link-1" }, Cancel));

            Assert.Equal([("LinkId", DbType.AnsiString), ("LinkId", DbType.AnsiString), ("LinkId", DbType.AnsiString)], handler.Seen);
        }

        [Fact]
        public async Task A_write_to_a_varchar_column_that_is_no_key_stays_nvarchar()
        {
            var view = database.Table<LinkedRow>();
            var row = new LinkedRow { Id = "a", LinkId = "link-1" };

            await view.Insert(row, Cancel);
            await view.Update(row, Cancel);
            await view.UpdateColumn(row, nameof(LinkedRow.LinkId), "link-2", Cancel);

            Assert.Equal([DbType.String, DbType.String, DbType.String], handler.Seen.Where(s => s.Item1 == "LinkId").Select(s => s.Item2));
        }

        [Theory]
        [InlineData("café Zoë Ångström")]
        [InlineData("café ł Ω Привет 😀")]
        public async Task A_value_written_to_a_varchar_column_keeps_what_the_server_would_keep(string text)
        {
            var view = database.Table<LinkedRow>();
            await view.Insert(new LinkedRow { Id = text, LinkId = text }, Cancel);
            var inserted = Assert.Single(await view.Query(Cancel));

            //The reference: the same text sent as nvarchar, as raw SQL does, and converted by the server.
            var sql = await TestSql.QuoteAsync(fixture, "INSERT INTO [linked_rows] ([Id], [LinkId]) VALUES (@Id, @LinkId)");
            await database.Execute(sql, new { Id = "reference", LinkId = text }, Cancel);
            var reference = (await view.QuerySingle(new { Id = "reference" }, Cancel))!.LinkId;

            //A varchar key and a varchar column that is no key read back alike.
            Assert.Equal(inserted.Id, inserted.LinkId);
            Assert.Equal(reference, inserted.LinkId);

            inserted.LinkId = "x";
            await view.Update(inserted, Cancel);
            inserted.LinkId = text;
            await view.Update(inserted, Cancel);

            Assert.Equal(reference, (await view.QuerySingle(new { inserted.Id }, Cancel))!.LinkId);
        }

        private sealed class RecordingHandler : TypeHandler<string, string>
        {
            public List<(string, DbType)> Seen { get; } = [];

            public override string ToStored(string value) => value;

            public override string FromStored(string value) => value;

            public override void PrepareParameter(DbParameter parameter, ColumnDescriptor column) => Seen.Add((column.Name, parameter.DbType));
        }
    }

    [Table("linked_rows")]
    public sealed class LinkedRow
    {
        [Column(Name = "Id", IsKey = true, Length = 40, TypeName = "varchar(40)")]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "LinkId", TypeName = "varchar(40)")]
        public string LinkId { get; set; } = string.Empty;
    }
}
