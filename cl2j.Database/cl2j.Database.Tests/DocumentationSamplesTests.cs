using System.Data;
using System.Data.Common;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace cl2j.Database.Tests.DocumentationSamples
{
    //The entities the pages assume: Order, Customer, Product and Part. They live in this namespace so
    //that the short names of the pages resolve here.
    [Table("Order")]
    public sealed class Order
    {
        [Column(Name = "Id", Key = KeyType.SelfGeneratedKey, Length = 36)]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "Total", Length = 18, Decimals = 2)]
        public decimal Total { get; set; }
    }

    [Table("Customer")]
    public sealed class Customer
    {
        [Column(Name = "Id", Key = KeyType.Key, Length = 36)]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "Balance", Length = 18, Decimals = 2)]
        public decimal Balance { get; set; }
    }

    [Table("Product")]
    public sealed class Product
    {
        [Column(Name = "Name", Key = KeyType.Key, Length = 100)]
        public string Name { get; set; } = string.Empty;

        [Column(Name = "Price", Length = 18, Decimals = 2)]
        public decimal Price { get; set; }
    }

    [Table("Part")]
    public sealed class Part
    {
        [Column(Name = "Code", Key = KeyType.Key, Length = 20)]
        public string Code { get; set; } = string.Empty;

        [Column(Name = "Label", Length = 100)]
        public string Label { get; set; } = string.Empty;
    }

    [Table("Reading")]
    public sealed class Reading
    {
        public int Id { get; set; }

        [Column(Name = "Sensor", Length = 10)]
        public string Sensor { get; set; } = string.Empty;

        [Column(Name = "Value")]
        public int Value { get; set; }
    }

    /// <summary>
    ///     The code of the pages <c>sessions.md</c> and <c>queries.md</c> (the sections on sessions, on
    ///     <c>Sql(...)</c> and on <c>AnsiString</c>) and <c>bulk-insert.md</c>, written as the pages show it.
    ///     It is only compiled: a sample the library no longer accepts stops the build. <see cref="DocumentationSamplesTests"/>
    ///     runs what needs no server. Keep the pages and <see cref="SamplePages"/> in step: a sample changed
    ///     in a page is changed here, and the other way round.
    /// </summary>
    public static class SamplePages
    {
        #region sessions.md, compiled

        //The opening sample.
        public static async Task Opening(IDatabase database, Customer customer)
        {
            await using var session = await database.BeginTransaction();

            var order = new Order { Id = await session.Table<Order>().NewKey<string>(), Total = 10m };
            await session.Table<Order>().Insert(order);
            await session.Table<Customer>().UpdateColumn(customer, "Balance", customer.Balance - 10m);
            var paid = await session.Sql($"SELECT * FROM [Order] WHERE [Total] >= {5m}").Query<Order>();
            Assert.NotNull(paid);

            await session.Commit();
        }

        //Three ways to get one.
        public static async Task ThreeWays(IDatabase database, Order order, string id)
        {
            await using (var session = await database.OpenSession())            // no transaction
            {
                var customers = await session.Table<Customer>().Query();
                var again = await session.Table<Customer>().QueryKey(id);        // same connection as the line above
                Assert.NotNull(customers);
                Assert.NotNull(again);
            }

            await using (var session = await database.BeginTransaction(IsolationLevel.Serializable))
            {
                await session.Table<Order>().Insert(order);
                await session.Rollback();                                        // or Commit(); neither is needed to dispose
            }
        }

        //Ownership.
        public static async Task Ownership(IDatabase database, Order order)
        {
            await using var connection = await database.CreateConnection();      // or the connection another library opened
            await using var transaction = await connection.BeginTransactionAsync();

            await using (var session = database.Use(connection, transaction))
            {
                await session.Table<Order>().Insert(order);
            }                                                                    // nothing committed, nothing closed

            await transaction.CommitAsync();                                     // the owner commits
        }

        //Handing the connection to another library.
        public static async Task HandingOver(IDatabase database, Order order)
        {
            await using var session = await database.BeginTransaction();
            await session.Table<Order>().Insert(order);

            await using var command = session.Connection.CreateCommand();
            command.Transaction = session.Transaction;                           // the same transaction
            command.CommandText = "UPDATE [Stock] SET [Quantity] = [Quantity] - 1 WHERE [Id] = 7";
            await command.ExecuteNonQueryAsync();

            await session.Commit();                                              // both writes commit together
        }

        //Use, the other way.
        public static async Task Save(IDatabase database, DbConnection connection, DbTransaction transaction, Order order)
        {
            await using var session = database.Use(connection, transaction);   // releases the session only
            await session.Table<Order>().Insert(order);
        }                                                                      // the caller commits

        #endregion

        #region queries.md, compiled

        public static async Task RawSqlOnASession(IDatabase database)
        {
            await using var session = await database.BeginTransaction();

            var cheap = await session.Query<Product>("SELECT * FROM [Product] WHERE [Price] < @max", new { max = 20m });
            var one = await session.QuerySingle<Product>("SELECT TOP 1 * FROM [Product] WHERE [Name] = @n", new { n = "x" });
            int raised = await session.Execute("UPDATE [Product] SET [Price] = [Price] * 1.1 WHERE [Price] < @max", new { max = 20m });
            await foreach (var product in session.QueryStream<Product>("SELECT * FROM [Product] ORDER BY [Name]"))
                Console.WriteLine(product.Name);
            Assert.NotNull(cheap);
            Assert.NotNull(one);
            Assert.True(raised >= 0);

            await session.Commit();
        }

        public static async Task InterpolatedSql(IDatabase database, string name, string id)
        {
            var min = 20m;
            var cheap = await database.Sql($"SELECT * FROM [Product] WHERE [Price] < {min} ORDER BY [Name]").Query<Product>();
            var one = await database.Sql($"SELECT TOP 1 * FROM [Product] WHERE [Name] = {name}").QuerySingle<Product>();
            int deleted = await database.Sql($"DELETE FROM [Product] WHERE [Price] < {min}").Execute();
            Assert.NotNull(cheap);
            Assert.NotNull(one);
            Assert.True(deleted >= 0);

            await foreach (var product in database.Sql($"SELECT * FROM [Product] WHERE [Price] < {min}").QueryStream<Product>())
                Console.WriteLine(product.Name);

            await using var session = await database.BeginTransaction();
            await session.Sql($"UPDATE [Product] SET [Price] = {min} WHERE [Id] = {id}").Execute();   // in the session's transaction
        }

        public static async Task HolesAreValues(IDatabase database)
        {
            var attack = "x'; DROP TABLE [Product]; --";
            var none = await database.Sql($"SELECT * FROM [Product] WHERE [Name] = {attack}").Query<Product>();   // compared as a value: no row
            Assert.NotNull(none);

            var term = "tea";
            var like = await database.Sql($"SELECT * FROM [Product] WHERE [Name] LIKE {"%" + term + "%"}").Query<Product>();
            Assert.NotNull(like);
        }

        public static async Task OptionalFilter(IDatabase database)
        {
            int? maxPrice = null;                                       // or a value
            var rows = await database.Sql($"SELECT * FROM [Product] WHERE ({maxPrice} IS NULL OR [Price] <= {maxPrice})").Query<Product>();
            Assert.NotNull(rows);
        }

        public static async Task AnsiStrings(IDatabase database, string code, string label)
        {
            var part = await database.Query<Part>("SELECT * FROM [Part] WHERE [Code] = @code", new { code = new AnsiString(code) });
            var same = await database.Sql($"SELECT * FROM [Part] WHERE [Code] = {new AnsiString(code)}").QuerySingle<Part>();
            await database.Execute("UPDATE [Part] SET [Label] = @label WHERE [Code] = @code", new { label, code = new AnsiString(code, 20) });
            Assert.NotNull(part);
            Assert.NotNull(same);
        }

        public static async Task AnsiOptionalFilter(IDatabase database)
        {
            AnsiString? code = null;
            var rows = await database.Sql($"SELECT * FROM [Part] WHERE ({code} IS NULL OR [Code] = {code})").Query<Part>();
            Assert.NotNull(rows);
        }

        #endregion

        #region bulk-insert.md, compiled

        public static async Task StreamedBulkInsert(IDatabase database)
        {
            await using var connection = await database.CreateConnection();

            var rows = Enumerable.Range(0, 100_000)
                .Select(i => new Reading { Sensor = "s" + (i % 10), Value = i });   // lazy: one object at a time

            await connection.BulkInsert(rows);
        }

        public static async Task ReadTheSourceFirst(IDatabase database)
        {
            await using var connection = await database.CreateConnection();

            var readings = await connection.Query<Reading>();                    // read first, then write
            await connection.Table<Reading>("ReadingStaging").BulkInsert(readings);
        }

        #endregion
    }

    /// <summary>
    ///     What the samples of <see cref="SamplePages"/> do where a server is not needed: the text and
    ///     parameters a <c>Sql(...)</c> sample renders to, the holes the pages say are refused or accepted,
    ///     and a <c>Use</c> session over a connection that talks to nothing. The round trips the pages cite
    ///     are in the tests they name.
    /// </summary>
    public class DocumentationSamplesTests
    {
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        #region Run: what Sql(...) renders to

        [Fact]
        public void A_sample_hole_is_one_parameter_named_with_the_marker_of_the_provider()
        {
            var database = NewDatabase();
            var min = 20m;

            var rendered = database.Sql($"SELECT * FROM [Product] WHERE [Price] < {min} ORDER BY [Name]").Render(new DocBuilder());

            Assert.Equal("SELECT * FROM [Product] WHERE [Price] < @p0 ORDER BY [Name]", rendered.Text);
            var parameter = Assert.Single(rendered.Parameters);
            Assert.Equal("p0", parameter.Name);
            Assert.Equal(20m, parameter.Value);
        }

        [Fact]
        public void A_sample_name_the_text_already_uses_is_not_generated()
        {
            var value = 1;

            var rendered = NewDatabase().Sql($"DECLARE @p0 INT = {value}; SELECT @p0").Render(new DocBuilder());

            Assert.Equal("DECLARE @p0 INT = @p_0; SELECT @p0", rendered.Text);
        }

        [Fact]
        public void A_sample_value_used_in_two_holes_is_two_parameters()
        {
            var name = "x";

            var rendered = NewDatabase().Sql($"SELECT {name}, {name}").Render(new DocBuilder());

            Assert.Equal(2, rendered.Parameters.Count);
        }

        [Fact]
        public void The_injection_sample_sends_its_attack_as_the_value_of_a_parameter()
        {
            var attack = "x'; DROP TABLE [Product]; --";

            var rendered = NewDatabase().Sql($"SELECT * FROM [Product] WHERE [Name] = {attack}").Render(new DocBuilder());

            Assert.Equal("SELECT * FROM [Product] WHERE [Name] = @p0", rendered.Text);
            Assert.Equal(attack, Assert.Single(rendered.Parameters).Value);
        }

        [Fact]
        public void The_LIKE_sample_puts_the_percent_signs_in_the_value()
        {
            var term = "tea";

            var rendered = NewDatabase().Sql($"SELECT * FROM [Product] WHERE [Name] LIKE {"%" + term + "%"}").Render(new DocBuilder());

            Assert.Equal("SELECT * FROM [Product] WHERE [Name] LIKE @p0", rendered.Text);
            Assert.Equal("%tea%", Assert.Single(rendered.Parameters).Value);
        }

        [Fact]
        public void A_percent_before_a_quoted_looking_hole_is_not_refused_and_compares_with_the_placeholder_text()
        {
            //The page says so: LIKE '%{term}%' is not caught. It runs, and compares with the text %@p0%.
            var term = "tea";

            var rendered = NewDatabase().Sql($"SELECT * FROM [Product] WHERE [Name] LIKE '%{term}%'").Render(new DocBuilder());

            Assert.Equal("SELECT * FROM [Product] WHERE [Name] LIKE '%@p0%'", rendered.Text);
        }

        [Fact]
        public void The_optional_filter_sample_declares_its_null_with_the_type_of_its_hole()
        {
            int? maxPrice = null;

            var rendered = NewDatabase().Sql($"SELECT * FROM [Product] WHERE ({maxPrice} IS NULL OR [Price] <= {maxPrice})").Render(new DocBuilder());

            Assert.Equal("SELECT * FROM [Product] WHERE (@p0 IS NULL OR [Price] <= @p1)", rendered.Text);
            Assert.All(rendered.Parameters, parameter =>
            {
                Assert.Null(parameter.Value);
                Assert.Equal(typeof(int), parameter.Type);
            });
        }

        [Fact]
        public void The_AnsiString_hole_sample_carries_the_AnsiString()
        {
            var code = "code-007";

            var rendered = NewDatabase().Sql($"SELECT * FROM [Part] WHERE [Code] = {new AnsiString(code)}").Render(new DocBuilder());

            Assert.Equal("SELECT * FROM [Part] WHERE [Code] = @p0", rendered.Text);
            Assert.Equal(new AnsiString(code), Assert.Single(rendered.Parameters).Value);
        }

        [Fact]
        public void The_AnsiString_null_sample_is_declared_as_an_AnsiString()
        {
            AnsiString? code = null;

            var rendered = NewDatabase().Sql($"SELECT * FROM [Part] WHERE ({code} IS NULL OR [Code] = {code})").Render(new DocBuilder());

            Assert.All(rendered.Parameters, parameter =>
            {
                Assert.Null(parameter.Value);
                Assert.Equal(typeof(AnsiString), parameter.Type);
            });
        }

        [Fact]
        public void A_double_brace_sample_reaches_the_text_as_one_brace()
        {
            var rendered = NewDatabase().Sql($"SELECT '{{literal}}'").Render(new DocBuilder());

            Assert.Equal("SELECT '{literal}'", rendered.Text);
        }

        #endregion

        #region Run: what the page says is refused, and what is not

        [Fact]
        public void The_holes_the_page_lists_as_refused_are_refused_as_the_string_is_built()
        {
            var database = NewDatabase();
            var code = "c";
            var id = 7;
            var a = 1;
            var b = 2;
            var price = 3.5m;
            var name = "n";
            var ids = new[] { "a", "b" };

            Assert.Throws<ArgumentException>(() => database.Sql($"WHERE [Code] = '{code}'"));
            Assert.Throws<ArgumentException>(() => database.Sql($"WHERE [Code] = {id}abc"));
            Assert.Throws<ArgumentException>(() => database.Sql($"WHERE [Code] = {id}_x"));
            Assert.Throws<ArgumentException>(() => database.Sql($"WHERE [Code] = {id}1"));
            Assert.Throws<ArgumentException>(() => database.Sql($"WHERE [Code] = {id}.x"));
            Assert.Throws<ArgumentException>(() => database.Sql($"WHERE [Code] IN ({a}{b})"));
            Assert.Throws<ArgumentException>(() => database.Sql($"WHERE [Price] = {price:N2}"));
            Assert.Throws<ArgumentException>(() => database.Sql($"WHERE [Name] = {name,10}"));
            var refused = Assert.Throws<ArgumentException>(() => database.Sql($"WHERE [Code] IN {ids}"));
            Assert.Contains("QueryKeys", refused.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void The_forms_the_page_says_to_write_instead_are_accepted()
        {
            var database = NewDatabase();
            var code = "c";
            var id = 7;
            var a = 1;
            var b = 2;

            var rendered = new[]
            {
                database.Sql($"WHERE [Code] = {code}").Render(new DocBuilder()).Text,
                database.Sql($"WHERE [Code] = {id} abc").Render(new DocBuilder()).Text,
                database.Sql($"WHERE [Code] = {id} + 1").Render(new DocBuilder()).Text,
                database.Sql($"WHERE [Code] IN ({a}, {b})").Render(new DocBuilder()).Text,
                database.Sql($"WHERE [Code] IN ({a} + {b})").Render(new DocBuilder()).Text,
                database.Sql($"WHERE [Code] = {"5"}::int").Render(new DocBuilder()).Text,
                database.Sql($"-- don't\nWHERE [Code] = {code}").Render(new DocBuilder()).Text,
            };

            Assert.Equal(7, rendered.Length);
            Assert.Equal("WHERE [Code] = @p0::int", rendered[5]);
        }

        [Fact]
        public void A_string_and_a_byte_array_are_one_value_each_and_accepted()
        {
            var database = NewDatabase();
            var text = "abc";
            var bytes = new byte[] { 1, 2 };

            Assert.Equal(2, database.Sql($"SELECT {text}, {bytes}").Render(new DocBuilder()).Parameters.Count);
        }

        [Fact]
        public void A_name_character_before_a_hole_is_not_refused()
        {
            //The page says so: x{a} is not caught; it names a parameter the server does not know.
            var a = 1;

            Assert.Equal("SELECT x@p0", NewDatabase().Sql($"SELECT x{a}").Render(new DocBuilder()).Text);
        }

        #endregion

        #region Run: AnsiString

        [Fact]
        public void The_AnsiString_samples_build_with_and_without_a_length()
        {
            var plain = new AnsiString("code-007");
            var sized = new AnsiString("code-007", 20);

            Assert.Null(plain.Length);
            Assert.Equal(20, sized.Length);
            Assert.Equal("code-007", sized.Value);
        }

        [Fact]
        public void The_page_is_right_that_a_string_does_not_convert_to_AnsiString()
        {
            Assert.Null(typeof(AnsiString).GetMethod("op_Implicit"));
            Assert.Null(typeof(AnsiString).GetMethod("op_Explicit"));
        }

        #endregion

        #region Run: a Use session over a connection that talks to nothing

        [Fact]
        public async Task A_use_session_runs_the_raw_sql_samples_and_releases_only_the_session()
        {
            var database = NewDatabase();
            await using var connection = new RecordingDbConnection();
            var min = 20m;

            await using (var session = database.Use(connection))
            {
                Assert.Same(connection, session.Connection);
                Assert.Null(session.Transaction);
                var raised = await session.Execute("UPDATE [Product] SET [Price] = [Price] * 1.1 WHERE [Price] < @max", new { max = min }, Token);
                var deleted = await session.Sql($"DELETE FROM [Product] WHERE [Price] < {min}").Execute(Token);
                Assert.Equal(1, raised);
                Assert.Equal(1, deleted);
            }

            //The page: the end of the block releases the session only, the owner closes the connection.
            Assert.Equal(ConnectionState.Open, connection.State);
            Assert.False(connection.WasDisposed);
            Assert.Equal(2, connection.Commands.Count);
        }

        [Fact]
        public async Task A_disposed_session_throws_ObjectDisposedException_as_the_page_says()
        {
            var database = NewDatabase();
            await using var connection = new RecordingDbConnection();
            var session = database.Use(connection);
            await session.DisposeAsync();

            await Assert.ThrowsAsync<ObjectDisposedException>(() => session.Execute("DELETE FROM [x]", null, Token));
            Assert.Throws<ObjectDisposedException>(() => session.Table<Order>());
        }

        [Fact]
        public async Task A_session_of_a_database_without_a_command_builder_is_refused_as_the_page_says()
        {
            var database = new LegacyDatabase();

            await Assert.ThrowsAsync<InvalidOperationException>(() => database.OpenSession(Token));
            await Assert.ThrowsAsync<InvalidOperationException>(() => database.BeginTransaction(cancellationToken: Token));
            Assert.Throws<InvalidOperationException>(() => database.Use(new RecordingDbConnection()));
        }

        [Fact]
        public async Task Commit_and_Rollback_are_refused_on_a_Use_session_as_the_page_says()
        {
            var database = NewDatabase();
            await using var connection = new RecordingDbConnection();
            await using var session = database.Use(connection);

            await Assert.ThrowsAsync<InvalidOperationException>(() => session.Commit(Token));
            await Assert.ThrowsAsync<InvalidOperationException>(() => session.Rollback(Token));
        }

        #endregion

        #region Run: what bulk-insert.md says of nulls

        [Fact]
        public async Task A_null_sequence_and_a_null_element_both_fail_the_bulk_insert_as_the_page_says()
        {
            var database = NewDatabase();
            await using var connection = new RecordingDbConnection();

            await using var session = database.Use(connection);

            await Assert.ThrowsAsync<ArgumentNullException>(() => session.Table<Reading>().BulkInsert(null!, Token));
            Assert.NotNull(await Record.ExceptionAsync(() => session.Table<Reading>().BulkInsert([null!], Token)));
        }

        #endregion

        private static DocDatabase NewDatabase() => new(new DocBuilder());

        /// <summary>The test provider, taking the connection of these tests; parameters are <c>@name</c>.</summary>
        private sealed class DocBuilder : TestProviderCommandBuilder
        {
        }

        /// <summary>A database with a command builder, whose connections accept any command.</summary>
        private sealed class DocDatabase(DocBuilder commandBuilder)
            : BaseDatabase(commandBuilder, new DatabaseOptions(), NullLogger.Instance)
        {
            public override Task<DbConnection> CreateConnection() => Task.FromResult(Attach(new RecordingDbConnection()));
        }

        /// <summary>A database built without a command builder.</summary>
        private sealed class LegacyDatabase : BaseDatabase
        {
            public LegacyDatabase()
                : base(new DatabaseOptions(), NullLogger.Instance)
            {
            }

            public override Task<DbConnection> CreateConnection() => Task.FromResult<DbConnection>(new RecordingDbConnection());
        }
    }
}
