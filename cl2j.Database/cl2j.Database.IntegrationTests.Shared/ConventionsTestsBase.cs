using cl2j.Database.CommandBuilders;
using cl2j.Database.Configuration;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using cl2j.Database.Keys;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     Conventions against a real server, on entities that carry no cl2j attribute: a named
    ///     database gives them snake_case tables and columns, a key from a property named Code or Id and
    ///     a default string length. The default database of the same container sets no convention.
    /// </summary>
    public abstract class ConventionsTestsBase(IDatabaseFixture fixture) : IAsyncLifetime
    {
        private const string Snake = "cv_snake";

        private ServiceProvider provider = null!;
        private IDatabase plain = null!;
        private IDatabase snake = null!;

        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        private (IDatabase Database, TestTable Table)[] Tables =>
        [
            (plain, TestTable.Of<CvNote>()), (snake, TestTable.Of<CvNote>()), (snake, TestTable.Of<CvShipment>()), (snake, TestTable.Of<CvCountry>())
        ];

        public async ValueTask InitializeAsync()
        {
            var services = new ServiceCollection();
            fixture.AddDatabase(services, null, o => o.ConnectionString = fixture.ConnectionString);
            fixture.AddDatabase(services, Snake, o => o.ConnectionString = fixture.ConnectionString)
                .Conventions(c => c
                    .TableName(t => NamingConventions.SnakeCase(t.Name))
                    .ColumnName(p => NamingConventions.SnakeCase(p.Name))
                    .Key(p => p.Name is "Code" or "Id")
                    .DefaultStringLength(60));
            provider = services.BuildServiceProvider();
            plain = provider.GetRequiredService<IDatabase>();
            snake = provider.GetRequiredKeyedService<IDatabase>(Snake);

            foreach (var (owner, table) in Tables)
            {
                await using var session = await owner.OpenSession();
                await table.DropIfExists(session, Cancel);
                await table.Create(session, Cancel);
            }
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var (owner, table) in Tables)
            {
                await using var session = await owner.OpenSession();
                await table.DropIfExists(session, CancellationToken.None);
            }
            await provider.DisposeAsync();
            GC.SuppressFinalize(this);
        }

        //The columns of a table as the server describes them: name and maximum length.
        private async Task<Dictionary<string, long?>> CatalogColumns(string table)
        {
            await using var connection = await fixture.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT COLUMN_NAME, CHARACTER_MAXIMUM_LENGTH FROM INFORMATION_SCHEMA.COLUMNS
                WHERE TABLE_NAME = '{table}'{fixture.CatalogScopeFilter}
                """;

            var columns = new Dictionary<string, long?>(StringComparer.Ordinal);
            await using var reader = await command.ExecuteReaderAsync(Cancel);
            while (await reader.ReadAsync(Cancel))
                columns[reader.GetString(0)] = reader.IsDBNull(1) ? null : Convert.ToInt64(reader.GetValue(1), System.Globalization.CultureInfo.InvariantCulture);
            return columns;
        }

        private static CvShipment Shipment(string customer, int items) => new() { CustomerName = customer, ItemCount = items };

        [Fact]
        public async Task The_tables_are_created_with_the_names_and_lengths_of_the_conventions()
        {
            var shipment = await CatalogColumns("cv_shipment");
            var country = await CatalogColumns("cv_country");

            Assert.Equal(["code", "customer_name", "delivery_note", "item_count"], shipment.Keys.Order(StringComparer.Ordinal));
            Assert.Equal(60L, shipment["customer_name"]);
            Assert.Equal(60L, shipment["delivery_note"]);
            Assert.Equal(60L, country["code"]);
            Assert.Equal(60L, country["display_name"]);
        }

        [Fact]
        public async Task A_server_key_is_read_back_and_every_operation_reaches_its_row()
        {
            var table = snake.Table<CvShipment>();
            var item = Shipment("first", 1);

            await table.Insert(item, Cancel);
            Assert.True(item.Code > 0);
            Assert.Equal("first", (await table.QueryKey(item.Code, Cancel))!.CustomerName);

            item.ItemCount = 2;
            item.DeliveryNote = "door";
            await table.Update(item, Cancel);
            await table.UpdateColumn(item, "customer_name", "renamed", Cancel);

            var read = await table.QuerySingle(new { item.Code }, Cancel);
            Assert.Equal("renamed", read!.CustomerName);
            Assert.Equal(2, read.ItemCount);
            Assert.Equal("door", read.DeliveryNote);
            Assert.True(await table.Exists(new { CustomerName = "renamed" }, Cancel));
            Assert.Equal([item.Code], (await table.QueryKeys([item.Code], Cancel)).Select(s => s.Code));

            await table.Delete(item, Cancel);
            Assert.Empty(await table.Query(Cancel));

            var other = Shipment("by key", 3);
            await table.Insert(other, Cancel);
            await table.DeleteKey(other.Code, Cancel);
            Assert.Empty(await table.Query(Cancel));
        }

        [Fact]
        public async Task The_same_operations_work_through_the_facade()
        {
            var item = Shipment("facade", 4);
            await snake.Table<CvShipment>().Insert(item);

            Assert.True(item.Code > 0);
            item.ItemCount = 5;
            await snake.Table<CvShipment>().Update(item);
            Assert.Equal(5, (await snake.Table<CvShipment>().QuerySingle(new { item.Code }))!.ItemCount);
            Assert.Single(await snake.Table<CvShipment>().Query(new { CustomerName = "facade" }));
            await snake.Table<CvShipment>().DeleteKey(item.Code);
            Assert.Empty(await snake.Table<CvShipment>().Query());
        }

        [Fact]
        public async Task Bulk_insert_and_raw_reads_use_the_names_of_the_conventions()
        {
            var table = snake.Table<CvShipment>();

            await table.BulkInsert([Shipment("bulk a", 1), Shipment("bulk b", 2)], Cancel);

            var select = await table.BuildSelectStatement(await TestSql.QuoteAsync(fixture, "WHERE [item_count] > 1"), Cancel);
            await using var session = await snake.OpenSession(Cancel);
            var filtered = await session.Query<CvShipment>(select, cancellationToken: Cancel);
            var raw = await session.Query<CvShipment>(await TestSql.QuoteAsync(fixture, "SELECT * FROM [cv_shipment] ORDER BY [item_count]"), cancellationToken: Cancel);
            var streamed = new List<string>();
            await foreach (var row in table.QueryStream(Cancel))
                streamed.Add(row.CustomerName);

            Assert.Equal("bulk b", Assert.Single(filtered).CustomerName);
            Assert.Equal(["bulk a", "bulk b"], raw.Select(s => s.CustomerName));
            Assert.All(raw, s => Assert.True(s.Code > 0));
            Assert.Equal(["bulk a", "bulk b"], streamed.Order(StringComparer.Ordinal));
        }

        [Fact]
        public async Task Raw_sql_keeps_the_property_names_and_a_filter_of_the_library_hits_the_column()
        {
            await snake.Table<CvShipment>().Insert(Shipment("bound", 1), Cancel);
            await using var session = await snake.OpenSession(Cancel);
            var sql = await TestSql.QuoteAsync(fixture, "SELECT * FROM [cv_shipment] WHERE [customer_name] = @CustomerName");

            var raw = await session.Query<CvShipment>(sql, new { CustomerName = "bound" }, Cancel);
            var filtered = await snake.Table<CvShipment>().QuerySingle(new { CustomerName = "bound" }, Cancel);

            Assert.Equal("bound", Assert.Single(raw).CustomerName);
            Assert.Equal("bound", filtered!.CustomerName);
        }

        [Fact]
        public async Task A_string_key_takes_the_default_length_and_is_supplied_by_the_caller()
        {
            var table = snake.Table<CvCountry>();

            await table.Insert(new CvCountry { Code = "CA", DisplayName = "Canada" }, Cancel);

            Assert.Equal("Canada", (await table.QueryKey("CA", Cancel))!.DisplayName);
        }

        [Fact]
        public async Task One_type_lives_in_a_table_per_database_of_one_host()
        {
            await plain.Table<CvNote>().Insert(new CvNote { NoteText = "plain" }, Cancel);
            await snake.Table<CvNote>().Insert(new CvNote { NoteText = "snake" }, Cancel);

            Assert.Equal(["plain"], (await plain.Table<CvNote>().Query(Cancel)).Select(n => n.NoteText));
            Assert.Equal(["snake"], (await snake.Table<CvNote>().Query(Cancel)).Select(n => n.NoteText));
            Assert.Equal(["Id", "NoteText"], (await CatalogColumns("CvNote")).Keys.Order(StringComparer.Ordinal));
            Assert.Equal(["id", "note_text"], (await CatalogColumns("cv_note")).Keys.Order(StringComparer.Ordinal));
        }

        [Fact]
        public async Task A_type_named_by_conventions_and_its_twin_named_by_attributes_are_the_same()
        {
            var conventional = provider.GetRequiredKeyedService<ICommandBuilder>(Snake);
            var attributed = provider.GetRequiredService<ICommandBuilder>();
            var type = typeof(CvShipment);
            var twin = typeof(CvAttributedShipment);

            foreach (var statement in new Func<ICommandBuilder, Type, string>[]
            {
                (b, t) => b.CreateTableStatement(t).Text,
                (b, t) => b.InsertStatement(t).Text,
                (b, t) => b.UpdateStatement(t).Text,
                (b, t) => b.DeleteStatement(t).Text,
                (b, t) => b.QueryStatement(t).Text,
                (b, t) => b.QueryByKeyStatement(t).Text
            })
                Assert.Equal(statement(attributed, twin), statement(conventional, type));

            var item = Shipment("conventional", 7);
            await snake.Table<CvShipment>().Insert(item, Cancel);
            var other = new CvAttributedShipment { CustomerName = "attributed", ItemCount = 8 };
            await plain.Table<CvAttributedShipment>().Insert(other, Cancel);

            Assert.Equal("conventional", (await plain.Table<CvAttributedShipment>().QueryKey(item.Code, Cancel))!.CustomerName);
            Assert.Equal("attributed", (await snake.Table<CvShipment>().QueryKey(other.Code, Cancel))!.CustomerName);
        }
    }

    public class CvShipment
    {
        public int Code { get; set; }
        public string CustomerName { get; set; } = string.Empty;
        public int ItemCount { get; set; }
        public string? DeliveryNote { get; set; }
    }

    //What the conventions make of CvShipment, said by attributes.
    [Table("cv_shipment")]
    public class CvAttributedShipment
    {
        [Column(Name = "code", IsKey = true)]
        public int Code { get; set; }

        [Column(Name = "customer_name", Length = 60)]
        public string CustomerName { get; set; } = string.Empty;

        [Column(Name = "item_count")]
        public int ItemCount { get; set; }

        [Column(Name = "delivery_note", Length = 60)]
        public string? DeliveryNote { get; set; }
    }

    public class CvCountry
    {
        public string Code { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
    }

    public class CvNote
    {
        public int Id { get; set; }
        public string? NoteText { get; set; }
    }
}
