using System.Data.Common;
using cl2j.Database.DataAnnotations;
using Xunit;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     SQL Server escapes a <c>]</c> inside a bracketed identifier by doubling it, as
    ///     <c>QUOTENAME</c> does. Without that the bracket closes the identifier early and the rest of
    ///     the name is read as SQL. See issue #153.
    /// </summary>
    [Collection(SqlServerCollection.Name)]
    public class BracketNameTests(SqlServerFixture fixture) : IAsyncLifetime
    {
        public async ValueTask InitializeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            await DropAllAsync(connection);
            await RunAsync(connection, "IF SCHEMA_ID(N'od]d') IS NULL EXEC(N'CREATE SCHEMA [od]]d]')");
        }

        public async ValueTask DisposeAsync()
        {
            await using var connection = await fixture.OpenAsync();
            await DropAllAsync(connection);
            GC.SuppressFinalize(this);
        }

        //The child first: its foreign key holds the parent.
        private static async Task DropAllAsync(DbConnection connection)
        {
            await connection.DropTableIfExists(typeof(BracketChild), CancellationToken.None);
            await connection.DropTableIfExists(typeof(BracketParent), CancellationToken.None);
            await connection.DropTableIfExists(typeof(BracketColumns), CancellationToken.None);
        }

        [Fact]
        public async Task Every_operation_reaches_a_table_and_a_schema_whose_names_hold_a_bracket()
        {
            var token = TestContext.Current.CancellationToken;
            await using var connection = await fixture.OpenAsync();

            Assert.False(await connection.TableExists<BracketParent>());
            await connection.CreateTable<BracketParent>();
            Assert.True(await connection.TableExists<BracketParent>());

            await connection.Insert(new BracketParent { Id = "a", Label = "one" }, token);
            await connection.BulkInsert<BracketParent>([new() { Id = "b", Label = "two" }, new() { Id = "c", Label = "three" }], token);
            await connection.Update(new BracketParent { Id = "a", Label = "uno" }, token);
            await connection.UpdateColumn(new BracketParent { Id = "b" }, "Label", "dos", token);
            await connection.DeleteKey<BracketParent>("c", token);

            var rows = await connection.Query<BracketParent>((object?)null, token);
            Assert.Equal(["a:uno", "b:dos"], rows.Select(r => $"{r.Id}:{r.Label}").Order());
            Assert.Equal("uno", (await connection.QueryKey<BracketParent>("a", token))!.Label);

            Assert.Equal("par]ent", await ScalarAsync(connection, "SELECT name FROM sys.tables WHERE object_id = OBJECT_ID(N'[od]]d].[par]]ent]')"));
            Assert.Equal("PK_par]ent", await ScalarAsync(connection, "SELECT name FROM sys.key_constraints WHERE parent_object_id = OBJECT_ID(N'[od]]d].[par]]ent]')"));

            await connection.DropTable<BracketParent>();
            Assert.False(await connection.TableExists<BracketParent>());
        }

        [Fact]
        public async Task A_foreign_key_whose_name_holds_a_bracket_is_created_under_that_name()
        {
            var token = TestContext.Current.CancellationToken;
            await using var connection = await fixture.OpenAsync();
            await connection.CreateTable<BracketParent>();
            await connection.CreateTable<BracketChild>();

            await connection.Insert(new BracketParent { Id = "a", Label = "one" }, token);
            await connection.Insert(new BracketChild { ParentId = "a" }, token);

            Assert.Equal("FK_ch]ild", await ScalarAsync(connection, "SELECT name FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID(N'[od]]d].[ch]]ild]')"));
            Assert.Single(await connection.Query<BracketChild>((object?)null, token));
        }

        //Only the operations that name a column without binding a parameter after it: a bracket in a
        //column name is also a bracket in "@name", which SQL Server refuses. See the report of #153.
        [Fact]
        public async Task A_column_whose_name_holds_a_bracket_is_created_bulk_filled_and_read()
        {
            var token = TestContext.Current.CancellationToken;
            await using var connection = await fixture.OpenAsync();
            await connection.CreateTable<BracketColumns>();

            await connection.BulkInsert<BracketColumns>([new() { Number = 1, Text = "one" }, new() { Number = 2, Text = "two" }], token);

            var rows = await connection.Query<BracketColumns>((object?)null, token);
            Assert.Equal(["1:one", "2:two"], rows.Select(r => $"{r.Number}:{r.Text}").Order());
            Assert.Equal("Te]xt", await ScalarAsync(connection, "SELECT name FROM sys.columns WHERE object_id = OBJECT_ID(N'[col]]umns]') AND name <> N'Num]ber'"));
            Assert.Equal("PK_col]umns", await ScalarAsync(connection, "SELECT name FROM sys.key_constraints WHERE parent_object_id = OBJECT_ID(N'[col]]umns]')"));
        }

        private static async Task RunAsync(DbConnection connection, string sql)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        private static async Task<string?> ScalarAsync(DbConnection connection, string sql)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            return (string?)await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
        }

        [Table("par]ent", Schema = "od]d")]
        public class BracketParent
        {
            [Column(Key = KeyType.SelfGeneratedKey, Length = 20)]
            public string Id { get; set; } = string.Empty;

            [Column(Length = 50)]
            public string Label { get; set; } = string.Empty;
        }

        [Table("ch]ild", Schema = "od]d")]
        public class BracketChild
        {
            [Column(Key = KeyType.Key)]
            public int Id { get; set; }

            [Column(Length = 20)]
            [ForeignKey("FK_ch]ild", "par]ent", "Id", "od]d")]
            public string ParentId { get; set; } = string.Empty;
        }

        //Two keys, so that the primary key is a named constraint.
        [Table("col]umns")]
        public class BracketColumns
        {
            [Column(Name = "Num]ber", Key = KeyType.Key)]
            public int Number { get; set; }

            [Column(Name = "Te]xt", Key = KeyType.Key, Length = 20)]
            public string Text { get; set; } = string.Empty;
        }
    }
}
