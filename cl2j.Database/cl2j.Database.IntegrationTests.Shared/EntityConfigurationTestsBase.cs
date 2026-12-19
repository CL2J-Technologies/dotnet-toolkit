using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using cl2j.Database.Keys;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     A model described in code, <c>Entity&lt;T&gt;</c>, against a real server: the tables are
    ///     created from it, and every value is written and read back through it. The default database
    ///     configures a class without any attribute and overrides an attribute; two named databases on
    ///     the same server map one class to two tables.
    /// </summary>
    public abstract class EntityConfigurationTestsBase(IDatabaseFixture fixture) : IAsyncLifetime
    {
        private const string First = "ec_first";
        private const string Second = "ec_second";

        private ServiceProvider provider = null!;
        private IDatabase database = null!;
        private IDatabase first = null!;
        private IDatabase second = null!;

        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        private (IDatabase Database, TestTable Table)[] Tables =>
        [
            (database, TestTable.Of<EcPlainItem>()), (database, TestTable.Of<EcOverriddenRow>()), (first, TestTable.Of<EcSharedItem>()), (second, TestTable.Of<EcSharedItem>())
        ];

        public async ValueTask InitializeAsync()
        {
            var services = new ServiceCollection();
            fixture.AddDatabase(services, null, o => o.ConnectionString = fixture.ConnectionString)
                .Entity<EcPlainItem>(e =>
                {
                    e.Table("EcPlainItems");
                    e.Key(o => o.Id).Generated(new GuidV7KeyGenerator());
                    e.Column(o => o.Label).Length(50).Required();
                    e.Column(o => o.Tags).Json();
                    e.Ignore(o => o.TagCount);
                })
                .Entity<EcOverriddenRow>(e => e.Column(o => o.Caption).Name("Caption").Length(60));
            fixture.AddDatabase(services, First, o => o.ConnectionString = fixture.ConnectionString)
                .Entity<EcSharedItem>(e => e.Table("EcFirstItems"))
                .Entity<EcFkChild>(e => e.Table("EcFkChildFirst"));
            fixture.AddDatabase(services, Second, o => o.ConnectionString = fixture.ConnectionString)
                .Entity<EcSharedItem>(e =>
                {
                    e.Table("EcSecondItems");
                    e.Column(o => o.Label).Name("Caption");
                })
                .Entity<EcFkChild>(e => e.Table("EcFkChildSecond"));
            provider = services.BuildServiceProvider();
            database = provider.GetRequiredService<IDatabase>();
            first = provider.GetRequiredKeyedService<IDatabase>(First);
            second = provider.GetRequiredKeyedService<IDatabase>(Second);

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

        //The columns of a table as the server describes them: name, maximum length, nullable.
        private async Task<Dictionary<string, (int? Length, bool Nullable)>> CatalogColumns(string table)
        {
            await using var connection = await fixture.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT COLUMN_NAME, CHARACTER_MAXIMUM_LENGTH, IS_NULLABLE FROM INFORMATION_SCHEMA.COLUMNS
                WHERE TABLE_NAME = '{table}'{fixture.CatalogScopeFilter}
                """;

            var columns = new Dictionary<string, (int?, bool)>(StringComparer.Ordinal);
            await using var reader = await command.ExecuteReaderAsync(Cancel);
            while (await reader.ReadAsync(Cancel))
            {
                int? length = reader.IsDBNull(1) ? null : Convert.ToInt32(reader.GetValue(1), System.Globalization.CultureInfo.InvariantCulture);
                columns[reader.GetString(0)] = (length, string.Equals(reader.GetString(2), "YES", StringComparison.OrdinalIgnoreCase));
            }
            return columns;
        }

        [Fact]
        public async Task A_class_without_attributes_is_created_inserted_and_read_through_code_configuration()
        {
            await using var session = await database.OpenSession();
            var item = new EcPlainItem { Label = "configured", Tags = ["a", "b"] };

            await session.Table<EcPlainItem>().Insert(item, Cancel);

            Assert.Equal(7, item.Id.Version);
            var read = await session.Table<EcPlainItem>().QueryKey(item.Id, Cancel);
            Assert.Equal("configured", read!.Label);
            Assert.Equal(["a", "b"], read.Tags);

            var columns = await CatalogColumns("EcPlainItems");
            Assert.Equal(["Id", "Label", "Tags"], columns.Keys.Order(StringComparer.Ordinal));
            Assert.Equal(50, columns["Label"].Length);
            Assert.False(columns["Label"].Nullable);
        }

        [Fact]
        public async Task Code_configuration_overrides_an_attribute_on_the_same_column()
        {
            await using var session = await database.OpenSession();
            //Longer than the 10 characters of the attribute: the 60 of the code are what the table has.
            var caption = new string('c', 40);

            await session.Table<EcOverriddenRow>().Insert(new EcOverriddenRow { Code = "one", Caption = caption }, Cancel);

            Assert.Equal(caption, (await session.Table<EcOverriddenRow>().QueryKey("one", Cancel))!.Caption);
            var columns = await CatalogColumns("EcOverridden");
            Assert.Equal(60, columns["Caption"].Length);
            Assert.DoesNotContain("OldCaption", columns.Keys);
        }

        [Fact]
        public async Task Two_databases_on_one_server_map_one_type_to_two_tables()
        {
            await first.Table<EcSharedItem>().Insert(new EcSharedItem { Label = "first" }, Cancel);
            await second.Table<EcSharedItem>().Insert(new EcSharedItem { Label = "second" }, Cancel);
            await second.Table<EcSharedItem>().Insert(new EcSharedItem { Label = "second again" }, Cancel);

            var fromFirst = await first.Table<EcSharedItem>().Query(Cancel);
            var fromSecond = await second.Table<EcSharedItem>().Query(Cancel);

            Assert.Equal(["first"], fromFirst.Select(i => i.Label));
            Assert.Equal(["second", "second again"], fromSecond.Select(i => i.Label).Order(StringComparer.Ordinal));
            Assert.Contains("Label", (await CatalogColumns("EcFirstItems")).Keys);
            Assert.Contains("Caption", (await CatalogColumns("EcSecondItems")).Keys);
        }

        //The children first: a referenced table cannot be dropped before them.
        private async Task DropForeignKeyTables(CancellationToken cancellationToken)
        {
            await using (var session = await first.OpenSession(cancellationToken))
                await session.Table<EcFkChild>().DropTableIfExists(cancellationToken);
            await using (var session = await second.OpenSession(cancellationToken))
                await session.Table<EcFkChild>().DropTableIfExists(cancellationToken);
            await using (var session = await database.OpenSession(cancellationToken))
                await session.Table<EcFkParent>().DropTableIfExists(cancellationToken);
        }

        private async Task<List<string>> ForeignKeyNames(params string[] tables)
        {
            await using var connection = await fixture.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT CONSTRAINT_NAME FROM INFORMATION_SCHEMA.TABLE_CONSTRAINTS
                WHERE CONSTRAINT_TYPE = 'FOREIGN KEY' AND TABLE_NAME IN ({string.Join(", ", tables.Select(t => $"'{t}'"))}){fixture.CatalogScopeFilter}
                """;

            var names = new List<string>();
            await using var reader = await command.ExecuteReaderAsync(Cancel);
            while (await reader.ReadAsync(Cancel))
                names.Add(reader.GetString(0));
            return names;
        }

        [Fact]
        public async Task Two_databases_on_one_server_map_a_type_with_a_foreign_key_to_two_tables()
        {
            await DropForeignKeyTables(Cancel);
            try
            {
                await using (var session = await database.OpenSession())
                {
                    await session.Table<EcFkParent>().CreateTable(Cancel);
                    await session.Table<EcFkParent>().Insert(new EcFkParent { Code = "p1" }, Cancel);
                }

                //A constraint name is unique within a schema on SQL Server and MySQL: the second table
                //made from the type must not claim the name the attribute gives.
                await first.Table<EcFkChild>().CreateTable(Cancel);
                await second.Table<EcFkChild>().CreateTable(Cancel);
                await first.Table<EcFkChild>().Insert(new EcFkChild { ParentCode = "p1" }, Cancel);
                await second.Table<EcFkChild>().Insert(new EcFkChild { ParentCode = "p1" }, Cancel);

                Assert.Equal("p1", Assert.Single(await first.Table<EcFkChild>().Query(Cancel)).ParentCode);
                Assert.Equal("p1", Assert.Single(await second.Table<EcFkChild>().Query(Cancel)).ParentCode);
                var names = await ForeignKeyNames("EcFkChildFirst", "EcFkChildSecond");
                Assert.Equal(2, names.Count);
                Assert.Equal(2, names.Distinct(StringComparer.Ordinal).Count());
                Assert.All(names, n => Assert.StartsWith("FK_EcFkChild_Parent_", n, StringComparison.Ordinal));
            }
            finally
            {
                await DropForeignKeyTables(CancellationToken.None);
            }
        }
    }

    /// <summary>The table the children of <see cref="EcFkChild"/> reference.</summary>
    [Table("EcFkParents")]
    public sealed class EcFkParent
    {
        [Column(Key = KeyType.Key, Length = 20)]
        public string Code { get; set; } = string.Empty;
    }

    /// <summary>A class whose attribute names a foreign key, given a table in code on two databases.</summary>
    public sealed class EcFkChild
    {
        public int Id { get; set; }

        [Column(Length = 20)]
        [ForeignKey("FK_EcFkChild_Parent", "EcFkParents", "Code")]
        public string ParentCode { get; set; } = string.Empty;
    }

    /// <summary>No cl2j attribute: the default database describes it in code.</summary>
    public sealed class EcPlainItem
    {
        public Guid Id { get; set; }

        public string Label { get; set; } = string.Empty;

        public List<string> Tags { get; set; } = [];

        //Get-only: a read could not fill it, so it must not be a column.
        public int TagCount => Tags.Count;
    }

    [Table("EcOverridden")]
    public sealed class EcOverriddenRow
    {
        [Column(Key = KeyType.Key, Length = 20)]
        public string Code { get; set; } = string.Empty;

        [Column(Name = "OldCaption", Length = 10)]
        public string Caption { get; set; } = string.Empty;
    }

    /// <summary>One class, a table in each of two databases on the same server.</summary>
    public sealed class EcSharedItem
    {
        public int Id { get; set; }

        [Column(Length = 50)]
        public string Label { get; set; } = string.Empty;
    }
}
