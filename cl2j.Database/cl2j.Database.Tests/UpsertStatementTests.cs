using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Descriptors;
using cl2j.Database.Keys;
using cl2j.Database.MySql;
using cl2j.Database.SqlServer;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     The text of <c>Upsert</c> and <c>InsertIfNotExists</c> on SQL Server and MySQL (#238).
    ///     PostgreSQL's is in cl2j.Database.PostgreSql.Tests.
    /// </summary>
    public class UpsertStatementTests
    {
        private sealed class Product
        {
            [Column(IsKey = true, Length = 40)]
            public string Id { get; set; } = string.Empty;

            public string Code { get; set; } = string.Empty;

            public string Label { get; set; } = string.Empty;
        }

        private sealed class Titled
        {
            [Column(IsKey = true, TypeName = "nvarchar(40)")]
            public string Id { get; set; } = string.Empty;

            public string Label { get; set; } = string.Empty;
        }

        private sealed class Numbered
        {
            [Column(IsKey = true, KeySource = KeySource.Server)]
            public int Id { get; set; }

            public string Code { get; set; } = string.Empty;

            public string Label { get; set; } = string.Empty;
        }

        private sealed class Line
        {
            [Column(IsKey = true)]
            public int Order { get; set; }

            [Column(IsKey = true)]
            public int Number { get; set; }

            public string Label { get; set; } = string.Empty;
        }

        private sealed class Heap
        {
            public string Code { get; set; } = string.Empty;

            public string Label { get; set; } = string.Empty;
        }

        private sealed class CountingBuilder : SqlServerCommandBuilder
        {
            public int Upserts { get; private set; }

            public int Inserts { get; private set; }

            public override TextStatement GetUpsertStatement(UpsertDescriptor upsert)
            {
                Upserts++;
                return base.GetUpsertStatement(upsert);
            }

            public override TextStatement GetInsertIfNotExistsStatement(UpsertDescriptor upsert)
            {
                Inserts++;
                return base.GetInsertIfNotExistsStatement(upsert);
            }
        }

        private sealed class PlainBuilder : RelationalCommandBuilder
        {
            public override bool Support(System.Data.Common.DbConnection connection) => false;

            protected override string QuoteIdentifier(string name) => name;

            protected override string CurrentSchemaExpression => "''";

            protected override string GetIdentityRetrieval(TableDescriptor table, ColumnDescriptor identity) => string.Empty;

            protected override string IdentityKeyDeclaration => string.Empty;

            protected override string GuidKeyDeclaration => string.Empty;

            protected override string GetJsonColumnType(ColumnAttribute attribute) => string.Empty;

            protected override string? MapClrType(Type type, ColumnDescriptor column) => null;

            protected override Task WriteBulkAsync(BulkWrite write, CancellationToken cancellationToken) => Task.CompletedTask;
        }

        private const string Begin = "DECLARE @cl2j_own bit = CASE WHEN @@TRANCOUNT = 0 THEN 1 ELSE 0 END;\n"
            + "IF @cl2j_own = 1 BEGIN SET XACT_ABORT ON; BEGIN TRANSACTION; END;\n";

        private const string End = "IF @cl2j_own = 1 COMMIT;";

        private const string Fail = "(SELECT 1 UNION ALL SELECT 2)";

        private static readonly SqlServerCommandBuilder SqlServer = new();

        private static readonly MySqlCommandBuilder MySql = new();

        private static UpsertDescriptor Of<T>(ICommandBuilder builder, string[]? match = null, string[]? insertOnly = null)
            => UpsertDescriptor.Create(TableDescriptorFactory.Create(typeof(T), builder.DatabaseFormatter), match, insertOnly);

        private static string Upsert<T>(ICommandBuilder builder, string[]? match = null, string[]? insertOnly = null)
            => builder.GetUpsertStatement(Of<T>(builder, match, insertOnly)).Text;

        private static string InsertIfNotExists<T>(ICommandBuilder builder, string[]? match = null)
            => builder.GetInsertIfNotExistsStatement(Of<T>(builder, match)).Text;

        [Fact]
        public void SqlServer_compares_a_string_key_whole_beside_the_parameter_that_seeks_it()
            => Assert.Equal(
                Begin
                + "UPDATE [Product] WITH (UPDLOCK, SERIALIZABLE) SET [Code]=@Code, [Label]=@Label WHERE [Id]=@cl2j_s_Id AND [Id]=@Id;\n"
                + "IF @@ROWCOUNT = 0 INSERT INTO [Product] ([Id],[Code],[Label]) VALUES (@Id,@Code,@Label);\n"
                + End,
                Upsert<Product>(SqlServer));

        [Fact]
        public void SqlServer_matches_a_key_declared_unicode_with_one_parameter()
            => Assert.Equal(
                Begin
                + "UPDATE [Titled] WITH (UPDLOCK, SERIALIZABLE) SET [Label]=@Label WHERE [Id]=@Id;\n"
                + "IF @@ROWCOUNT = 0 INSERT INTO [Titled] ([Id],[Label]) VALUES (@Id,@Label);\n"
                + End,
                Upsert<Titled>(SqlServer));

        [Fact]
        public void SqlServer_matches_every_column_of_a_composite_key()
            => Assert.Equal(
                Begin
                + "UPDATE [Line] WITH (UPDLOCK, SERIALIZABLE) SET [Label]=@Label WHERE [Order]=@Order AND [Number]=@Number;\n"
                + "IF @@ROWCOUNT = 0 INSERT INTO [Line] ([Order],[Number],[Label]) VALUES (@Order,@Number,@Label);\n"
                + End,
                Upsert<Line>(SqlServer));

        [Fact]
        public void SqlServer_counts_the_rows_of_another_match_before_writing_and_reads_the_key_back()
        {
            const string match = "[Code]=@cl2j_s_Code AND [Code]=@Code";

            Assert.Equal(
                Begin
                + $"IF (SELECT COUNT(*) FROM (SELECT TOP (2) 1 AS [x] FROM [Product] WITH (UPDLOCK, SERIALIZABLE) WHERE {match}) AS [m]) > 1"
                + " THROW 50000, N'More than one row of [Product] matches: the match of an upsert names one row.', 1;\n"
                + $"UPDATE [Product] WITH (UPDLOCK, SERIALIZABLE) SET [Label]=@Label WHERE {match};\n"
                + "IF @@ROWCOUNT = 0 INSERT INTO [Product] ([Id],[Code],[Label]) VALUES (@Id,@Code,@Label);\n"
                + $"SELECT [Id] FROM [Product] WHERE {match};\n"
                + End,
                Upsert<Product>(SqlServer, match: ["Code"]));
        }

        [Fact]
        public void SqlServer_reads_no_key_of_a_table_that_has_none()
            => Assert.DoesNotContain("\nSELECT ", Upsert<Heap>(SqlServer, match: ["Code"]), StringComparison.Ordinal);

        [Fact]
        public void SqlServer_leaves_the_row_alone_when_nothing_is_left_to_update()
            => Assert.Equal(
                "INSERT INTO [Line] ([Order],[Number],[Label]) SELECT @Order,@Number,@Label WHERE NOT EXISTS"
                + " (SELECT 1 FROM [Line] WITH (UPDLOCK, SERIALIZABLE) WHERE [Order]=@Order AND [Number]=@Number);",
                Upsert<Line>(SqlServer, insertOnly: ["Label"]));

        [Fact]
        public void SqlServer_still_counts_and_reads_the_key_when_another_match_leaves_nothing_to_update()
        {
            const string match = "[Code]=@cl2j_s_Code AND [Code]=@Code";

            var text = Upsert<Product>(SqlServer, match: ["Code"], insertOnly: ["Label"]);

            Assert.Equal(
                Begin
                + $"IF (SELECT COUNT(*) FROM (SELECT TOP (2) 1 AS [x] FROM [Product] WITH (UPDLOCK, SERIALIZABLE) WHERE {match}) AS [m]) > 1"
                + " THROW 50000, N'More than one row of [Product] matches: the match of an upsert names one row.', 1;\n"
                + $"INSERT INTO [Product] ([Id],[Code],[Label]) SELECT @Id,@Code,@Label WHERE NOT EXISTS (SELECT 1 FROM [Product] WITH (UPDLOCK, SERIALIZABLE) WHERE {match});\n"
                + $"SELECT [Id] FROM [Product] WHERE {match};\n"
                + End,
                text);
        }

        [Fact]
        public void SqlServer_doubles_the_quote_of_a_table_name_in_its_message()
        {
            var table = TableDescriptorFactory.Create(typeof(Product), SqlServer).MoveTo(new TableName("It's", null), SqlServer);

            var text = SqlServer.GetUpsertStatement(UpsertDescriptor.Create(table, ["Code"], null)).Text;

            Assert.Contains("N'More than one row of [It''s] matches", text, StringComparison.Ordinal);
            Assert.Contains("UPDATE [It's] WITH", text, StringComparison.Ordinal);
        }

        [Fact]
        public void SqlServer_inserts_if_not_exists_in_one_statement_and_answers_one_when_it_added()
            => Assert.Equal(
                "INSERT INTO [Product] ([Id],[Code],[Label]) SELECT @Id,@Code,@Label WHERE NOT EXISTS"
                + " (SELECT 1 FROM [Product] WITH (UPDLOCK, SERIALIZABLE) WHERE [Id]=@cl2j_s_Id AND [Id]=@Id);\n"
                + "IF @@ROWCOUNT = 1 SELECT 1;",
                InsertIfNotExists<Product>(SqlServer));

        [Fact]
        public void SqlServer_answers_the_identity_of_the_row_it_added()
            => Assert.Equal(
                "INSERT INTO [Numbered] ([Code],[Label]) SELECT @Code,@Label WHERE NOT EXISTS"
                + " (SELECT 1 FROM [Numbered] WITH (UPDLOCK, SERIALIZABLE) WHERE [Code]=@cl2j_s_Code AND [Code]=@Code);\n"
                + "IF @@ROWCOUNT = 1 SELECT CAST(SCOPE_IDENTITY() AS int);",
                InsertIfNotExists<Numbered>(SqlServer, match: ["Code"]));

        [Fact]
        public void MySql_refuses_to_write_over_a_row_that_does_not_have_the_key()
            => Assert.Equal(
                "INSERT INTO `Product` (`Id`,`Code`,`Label`) VALUES (@Id,@Code,@Label) ON DUPLICATE KEY UPDATE"
                + $" `Id`=IF(`Id`=@Id, `Id`, {Fail}), `Code`=@Code, `Label`=@Label",
                Upsert<Product>(MySql));

        [Fact]
        public void MySql_checks_every_column_of_a_composite_key()
            => Assert.Equal(
                "INSERT INTO `Line` (`Order`,`Number`,`Label`) VALUES (@Order,@Number,@Label) ON DUPLICATE KEY UPDATE"
                + $" `Order`=IF(`Order`=@Order AND `Number`=@Number, `Order`, {Fail}), `Label`=@Label",
                Upsert<Line>(MySql));

        [Fact]
        public void MySql_keeps_the_check_when_nothing_is_left_to_update()
            => Assert.Equal(
                "INSERT INTO `Line` (`Order`,`Number`,`Label`) VALUES (@Order,@Number,@Label) ON DUPLICATE KEY UPDATE"
                + $" `Order`=IF(`Order`=@Order AND `Number`=@Number, `Order`, {Fail})",
                Upsert<Line>(MySql, insertOnly: ["Label"]));

        [Fact]
        public void MySql_tells_an_added_row_from_a_found_one()
            => Assert.Equal(
                "DO LAST_INSERT_ID(0);"
                + "INSERT INTO `Product` (`Id`,`Code`,`Label`) VALUES (@Id,@Code,@Label) ON DUPLICATE KEY UPDATE"
                + $" `Id`=IF(`Id`=@Id AND LAST_INSERT_ID(18446744073709551615)>0, `Id`, {Fail});"
                + "SELECT 1 FROM DUAL WHERE LAST_INSERT_ID()<>18446744073709551615",
                InsertIfNotExists<Product>(MySql));

        [Fact]
        public void MySql_refuses_a_match_other_than_the_key()
        {
            foreach (var call in new Action[] { () => Upsert<Product>(MySql, match: ["Code"]), () => InsertIfNotExists<Product>(MySql, match: ["Code"]) })
                Assert.Contains("cannot choose the index", Assert.Throws<NotSupportedException>(call).Message, StringComparison.Ordinal);
        }

        [Fact]
        public void A_table_named_at_run_time_is_the_one_written()
        {
            var statements = new TableStatements(SqlServer, typeof(Product), new TableName("ProductCopy", "archive"));

            Assert.Contains("UPDATE [archive].[ProductCopy] WITH", statements.Upsert(null, null).Statement.Text, StringComparison.Ordinal);
            Assert.StartsWith("INSERT INTO [archive].[ProductCopy] ", statements.InsertIfNotExists(null).Statement.Text, StringComparison.Ordinal);
        }

        [Fact]
        public void The_statements_are_built_once_for_each_pair_of_column_lists()
        {
            var builder = new CountingBuilder();
            var statements = new TableStatements(builder, typeof(Product), null);

            var first = statements.Upsert(["Code"], ["Label"]);
            var again = statements.Upsert(["Code"], ["Label"]);
            var other = statements.Upsert(["Code"], null);
            var byKey = statements.Upsert(null, null);
            statements.InsertIfNotExists(["Code"]);
            statements.InsertIfNotExists(["Code"]);
            statements.InsertIfNotExists(null);

            Assert.Same(first.Statement, again.Statement);
            Assert.NotSame(first.Statement, other.Statement);
            Assert.True(byKey.Descriptor.MatchesKey);
            Assert.Equal(3, builder.Upserts);
            Assert.Equal(2, builder.Inserts);
        }

        [Fact]
        public void A_match_and_an_insert_only_list_are_not_taken_for_one_another()
        {
            var statements = new TableStatements(SqlServer, typeof(Product), null);

            Assert.NotSame(statements.Upsert(["Code", "Label"], null).Statement, statements.Upsert(["Code"], ["Label"]).Statement);
        }

        [Fact]
        public void A_builder_that_writes_none_says_so_by_its_name()
        {
            var builder = new PlainBuilder();
            var upsert = Of<Product>(SqlServer);

            foreach (var call in new Action[] { () => builder.GetUpsertStatement(upsert), () => builder.GetInsertIfNotExistsStatement(upsert) })
                Assert.Contains(nameof(PlainBuilder), Assert.Throws<NotSupportedException>(call).Message, StringComparison.Ordinal);
        }
    }
}
