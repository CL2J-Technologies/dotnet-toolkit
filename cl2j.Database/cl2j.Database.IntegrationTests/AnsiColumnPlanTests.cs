using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     Issue #241 on the server: a filter on a <c>varchar</c> column that is not a key seeks its
    ///     index. The negative control of <c>ParameterTypingPlanTests</c> shows that the same plans
    ///     carry <c>CONVERT_IMPLICIT</c> when the parameter is <c>nvarchar</c>.
    /// </summary>
    [Collection(SqlServerCollection.Name)]
    public class AnsiColumnPlanTests(SqlServerFixture fixture) : IAsyncLifetime
    {
        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        public async ValueTask InitializeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            await fixture.Database.Use(connection).Execute("""
                IF OBJECT_ID('LinkSeek') IS NOT NULL DROP TABLE [LinkSeek];
                IF OBJECT_ID('OtherCollation') IS NOT NULL DROP TABLE [OtherCollation];
                IF OBJECT_ID('Collated241') IS NOT NULL DROP TABLE [Collated241];
                CREATE TABLE [LinkSeek] ([Id] int IDENTITY PRIMARY KEY, [LinkId] varchar(36) NOT NULL);
                INSERT INTO [LinkSeek] ([LinkId])
                SELECT TOP (20000) CONCAT('link-', ROW_NUMBER() OVER (ORDER BY (SELECT NULL)))
                FROM sys.all_objects a CROSS JOIN sys.all_objects b;
                CREATE INDEX [IX_LinkSeek_LinkId] ON [LinkSeek] ([LinkId]);
                """, cancellationToken: Cancel);
        }

        public async ValueTask DisposeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            await fixture.Database.Use(connection).Execute("""
                IF OBJECT_ID('LinkSeek') IS NOT NULL DROP TABLE [LinkSeek];
                IF OBJECT_ID('OtherCollation') IS NOT NULL DROP TABLE [OtherCollation];
                IF OBJECT_ID('Collated241') IS NOT NULL DROP TABLE [Collated241];
                """, cancellationToken: Cancel);
            GC.SuppressFinalize(this);
        }

        [Theory]
        [InlineData("Query")]
        [InlineData("QuerySingle")]
        [InlineData("Exists")]
        public async Task A_filter_on_a_varchar_column_seeks_its_index(string operation)
        {
            await using var connection = await fixture.OpenAsync();
            var view = fixture.Database.Use(connection).Table<LinkSeekRow>();
            await fixture.Database.Use(connection).Execute("DBCC FREEPROCCACHE WITH NO_INFOMSGS", cancellationToken: Cancel);

            var filter = new { LinkId = "link-7" };
            if (operation == "Query")
                Assert.Single(await view.Query(filter, Cancel));
            else if (operation == "QuerySingle")
                Assert.NotNull(await view.QuerySingle(filter, Cancel));
            else
                Assert.True(await view.Exists(filter, Cancel));

            var plan = await FindPlan(connection, "LinkSeek");

            Assert.Contains("PhysicalOp=\"Index Seek\"", plan, StringComparison.Ordinal);
            Assert.DoesNotContain("CONVERT_IMPLICIT", plan, StringComparison.Ordinal);
        }

        [Fact]
        public async Task A_filter_on_a_column_that_names_its_collation_finds_what_its_code_page_holds()
        {
            await using var connection = await fixture.OpenAsync();
            var view = fixture.Database.Use(connection).Table<OtherCollationRow>();
            await view.CreateTable(Cancel);

            await view.Insert(new OtherCollationRow { Id = "a", Name = "Привет" }, Cancel);

            Assert.True(await view.Exists(new { Name = "Привет" }, Cancel));
        }

        [Theory]
        [InlineData("Cyrillic_General_CI_AS", "Привет")]
        [InlineData("Latin1_General_100_CI_AS_SC_UTF8", "Привет 😀")]
        public async Task A_write_to_a_column_collated_otherwise_than_declared_keeps_the_value(string collation, string text)
        {
            //The table says varchar and the entity says varchar: neither names the collation of the
            //column to the library.
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await CreateCollated(session, collation);
            var view = session.Table<CollatedRow>();

            await view.Insert(new CollatedRow { Id = "a", Name = text }, Cancel);
            Assert.Equal(text, (await view.QueryKey("a", Cancel))!.Name);

            await view.Update(new CollatedRow { Id = "a", Name = text + "!" }, Cancel);
            Assert.Equal(text + "!", (await view.QueryKey("a", Cancel))!.Name);

            await view.UpdateColumn(new CollatedRow { Id = "a" }, nameof(CollatedRow.Name), text, Cancel);
            Assert.Equal(text, (await view.QueryKey("a", Cancel))!.Name);
        }

        [Fact]
        public async Task A_filter_on_a_column_collated_otherwise_than_declared_is_varchar()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            await CreateCollated(session, "Cyrillic_General_CI_AS");
            var view = session.Table<CollatedRow>();
            await view.Insert(new CollatedRow { Id = "a", Name = "Привет" }, Cancel);
            await session.Execute("DBCC FREEPROCCACHE WITH NO_INFOMSGS", cancellationToken: Cancel);

            Assert.False(await view.Exists(new { Name = "link-7" }, Cancel));
            var plan = await FindPlan(connection, "Collated241");

            //The server converts the parameter to the collation of the column, which leaves the
            //index usable: the declaration is what has to be read here.
            Assert.Contains("(@Name varchar(8000))", plan, StringComparison.Ordinal);
            Assert.Contains("PhysicalOp=\"Index Seek\"", plan, StringComparison.Ordinal);
            //Pinned, not endorsed: a filter value the code page of the database does not hold misses
            //the row. Naming the collation in TypeName is the way out.
            Assert.False(await view.Exists(new { Name = "Привет" }, Cancel));
        }

        private static Task<int> CreateCollated(IDatabaseSession session, string collation)
            => session.Execute($"""
                IF OBJECT_ID('Collated241') IS NOT NULL DROP TABLE [Collated241];
                CREATE TABLE [Collated241] ([Id] varchar(10) PRIMARY KEY, [Name] varchar(40) COLLATE {collation} NOT NULL);
                CREATE INDEX [IX_Collated241_Name] ON [Collated241] ([Name]);
                """, cancellationToken: Cancel);

        private static async Task<string> FindPlan(System.Data.Common.DbConnection connection, string table)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT TOP 1 CAST(qp.query_plan AS nvarchar(max))
                FROM sys.dm_exec_cached_plans cp
                CROSS APPLY sys.dm_exec_query_plan(cp.plan_handle) qp
                CROSS APPLY sys.dm_exec_sql_text(cp.plan_handle) st
                WHERE st.text LIKE '%{table}%'
                  AND st.text NOT LIKE '%dm_exec_cached_plans%'
                  AND qp.query_plan IS NOT NULL
                """;

            return Assert.IsType<string>(await command.ExecuteScalarAsync(Cancel));
        }

        [Table("Collated241")]
        private sealed class CollatedRow
        {
            [Column(Name = "Id", IsKey = true, Length = 10)]
            public string Id { get; set; } = string.Empty;

            [Column(Name = "Name", TypeName = "varchar(40)")]
            public string Name { get; set; } = string.Empty;
        }

        [Table("LinkSeek")]
        private sealed class LinkSeekRow
        {
            [Column(Name = "Id", IsKey = true)]
            public int Id { get; set; }

            [Column(Name = "LinkId", TypeName = "varchar(36)")]
            public string LinkId { get; set; } = string.Empty;
        }

        [Table("OtherCollation")]
        private sealed class OtherCollationRow
        {
            [Column(Name = "Id", IsKey = true, Length = 10)]
            public string Id { get; set; } = string.Empty;

            [Column(Name = "Name", TypeName = "varchar(40) COLLATE Cyrillic_General_CI_AS")]
            public string Name { get; set; } = string.Empty;
        }
    }
}
