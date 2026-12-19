using System.Data;
using System.Data.Common;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using cl2j.Database.Keys;

namespace cl2j.Database.Tests.DocumentationSamples
{
    //The entities the pages assume: Order, Customer, Product and Part. They live in this namespace so
    //that the short names of the pages resolve here.
    [Table("Order")]
    public sealed class Order
    {
        [Column(Name = "Id", IsKey = true, KeySource = KeySource.Caller, Length = 36, KeyGenerator = typeof(StringKeys))]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "Total", Length = 18, Decimals = 2)]
        public decimal Total { get; set; }
    }

    [Table("Customer")]
    public sealed class Customer
    {
        [Column(Name = "Id", IsKey = true, Length = 36)]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "Balance", Length = 18, Decimals = 2)]
        public decimal Balance { get; set; }
    }

    [Table("Product")]
    public sealed class Product
    {
        [Column(Name = "Name", IsKey = true, Length = 100)]
        public string Name { get; set; } = string.Empty;

        [Column(Name = "Price", Length = 18, Decimals = 2)]
        public decimal Price { get; set; }
    }

    [Table("Part")]
    public sealed class Part
    {
        [Column(Name = "Code", IsKey = true, Length = 20)]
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
    ///     <c>Sql(...)</c> and on <c>AnsiString</c>), written as the pages show it. The samples of
    ///     <c>bulk-insert.md</c> are run against a server, by the <c>DocumentationSamplesTests</c> of the
    ///     PostgreSQL integration tests.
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
            await using var owner = await database.OpenSession();
            var connection = owner.Connection;                                   // or the connection another library opened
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
            protected override Task<DbConnection> CreateConnection() => Task.FromResult<DbConnection>(new RecordingDbConnection());
        }
    }
}

namespace cl2j.Database.Tests.DocumentationSamples.MigrationGuide
{
    using System.Reflection;
    using System.Text.RegularExpressions;
    using cl2j.Database.CommandBuilders;
    using cl2j.Database.DataAnnotations;
    using cl2j.Database.Databases;
    using cl2j.Database.Descriptors;
    using cl2j.Database.Exceptions;
    using cl2j.Database.Helpers;
    using cl2j.Database.Keys;
    using cl2j.Database.PostgreSql;
    using cl2j.Database.SqlServer;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;

    //The entities the migration guide (docs/migrating-to-7.md) assumes. They live in their own namespace
    //so that Order here is not the Order of the other pages.

    [Table("Order")]
    public sealed class Order
    {
        [Column(Name = "Id", Length = 40)]
        public string Id { get; set; } = null!;

        [Column(Name = "Total", Length = 18, Decimals = 2)]
        public decimal Total { get; set; }
    }

    [Table("Customer")]
    public sealed class Customer
    {
        //sample: PlainKey
        [Column(Name = "Id", IsKey = true, Length = 36)]
        public string Id { get; set; } = null!;
        //end sample

        [Column(Name = "Balance", Length = 18, Decimals = 2)]
        public decimal Balance { get; set; }
    }

    //sample: ShipmentKeys
    public sealed class ShipmentKeys : KeyGenerator<string>
    {
        private readonly PrefixedStringKeyGenerator prefixed = new("shp_");

        public override string NewKey(ColumnDescriptor column) => prefixed.NewKey(column);
    }
    //end sample

    [Table("Shipment")]
    public sealed class Shipment
    {
        //sample: GeneratedKeyOnTheAttribute
        [Column(Name = "Id", IsKey = true, KeyGenerator = typeof(ShipmentKeys), Length = 40)]
        public string Id { get; set; } = null!;
        //end sample

        [Column(Name = "Weight", Length = 10, Decimals = 2)]
        public decimal Weight { get; set; }
    }

    public sealed class InvoiceKeys : KeyGenerator<string>
    {
        private readonly PrefixedStringKeyGenerator prefixed = new("inv_");

        public override string NewKey(ColumnDescriptor column) => prefixed.NewKey(column);
    }

    [Table("Invoice")]
    public sealed class Invoice
    {
        //sample: CallerKey
        [Column(Name = "Id", KeySource = KeySource.Caller, KeyGenerator = typeof(InvoiceKeys), Length = 40)]
        public string Id { get; set; } = null!;
        //end sample

        [Column(Name = "Total", Length = 18, Decimals = 2)]
        public decimal Total { get; set; }
    }

    [Table("CallerCounter")]
    public sealed class CallerCounter
    {
        [Column(IsKey = true, KeySource = KeySource.Caller)]
        public int Id { get; set; }
    }

    //sample: SnowflakeKeys
    public sealed class SnowflakeKeys : KeyGenerator<long>
    {
        private long last;

        public override long NewKey(ColumnDescriptor column) => Interlocked.Increment(ref last);
    }
    //end sample

    [Table("Ledger")]
    public sealed class Ledger
    {
        //sample: CustomGeneratorKey
        [Column(Name = "Id", IsKey = true, KeyGenerator = typeof(SnowflakeKeys))]
        public long Id { get; set; }
        //end sample

        [Column(Name = "Note", Length = 100)]
        public string Note { get; set; } = string.Empty;
    }

    //sample: InjectedDatabases
    public sealed class ReportService(IDatabase primary, [FromKeyedServices("replica")] IDatabase replica)
    {
        public Task<List<Order>> Recent() => replica.Query<Order>("SELECT TOP 20 * FROM [Order] ORDER BY [Id] DESC");

        public Task Save(Order order) => primary.Table<Order>().Insert(order);
    }
    //end sample

    //sample: DerivedBuilderBulkInsert
    public sealed class TracedSqlServerBuilder : SqlServerCommandBuilder, ICommandBuilder
    {
        Task ICommandBuilder.BulkInsert<TIn>(DbConnection connection, IEnumerable<TIn> items, DatabaseOptions options, CancellationToken cancellationToken, DbTransaction? transaction)
        {
            // your own work here, then the builder's
            return BulkInsert(connection, items, options, cancellationToken, transaction);
        }
    }
    //end sample

    public sealed class AuditedSqlServerBuilder : SqlServerCommandBuilder
    {
        //sample: DerivedBuilderStatement
        public override TextStatement GetInsertStatement(TableDescriptor table)
        {
            var statement = base.GetInsertStatement(table);
            statement.Text += " -- audited";
            return statement;
        }
        //end sample
    }

    public sealed class RowByRowBuilder : SqlServerCommandBuilder
    {
        //sample: DerivedBuilderWriteBulk
        protected override async Task WriteBulkAsync(BulkWrite write, CancellationToken cancellationToken)
        {
            var values = new object[write.Columns.Count];
            while (await write.Rows.ReadAsync(cancellationToken))
            {
                write.Rows.GetValues(values);   // the stored values, in the order of write.Columns
                await InsertRow(write, values, cancellationToken);
            }
        }
        //end sample

        private static Task InsertRow(BulkWrite write, object[] values, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>
    ///     The code of <c>docs/migrating-to-7.md</c>, written as the page shows it: each sample sits between
    ///     <c>//sample: Name</c> and <c>//end sample</c>, and <see cref="MigrationGuideSamplesTests"/> checks that
    ///     the page's snippet marked <c>compiled: Name</c> has the same lines. A sample the library no longer
    ///     accepts stops the build; what needs no server is run by the tests.
    /// </summary>
    public static class MigrationPages
    {
        private static void Keep(params object?[] values) => Assert.NotNull(values);

        #region Wiring

        public static void Wiring(IServiceCollection services, string connectionString)
        {
            //sample: Wiring
            services.AddSqlServerDatabase(o => o.ConnectionString = connectionString);   // AddMySqlDatabase and AddPostgreSqlDatabase are the same
            //end sample
        }

        public static void NamedDatabases(IServiceCollection services, string primaryConnectionString, string replicaConnectionString, string reportingConnectionString)
        {
            //sample: NamedDatabases
            services.AddSqlServerDatabase(o => o.ConnectionString = primaryConnectionString);
            services.AddSqlServerDatabase("replica", o => o.ConnectionString = replicaConnectionString);
            services.AddPostgreSqlDatabase("reporting", o => o.ConnectionString = reportingConnectionString);
            //end sample
        }

        public static SqlServerDatabase HandBuilt(string connectionString, DatabaseOptions options, ILogger logger)
        {
            //sample: HandBuilt
            var database = new SqlServerDatabase(connectionString, options, logger, new SqlServerCommandBuilder());
            //end sample
            return database;
        }

        #endregion

        #region Entity calls

        public static async Task EntityCalls(IDatabase database, Order order)
        {
            //sample: EntityCalls
            await database.Table<Order>().Insert(order);
            await database.Table<Order>().Update(order);
            await database.Table<Order>().UpdateColumn(order, "Total", 12m);
            await database.Table<Order>().DeleteKey(order.Id);
            var all = await database.Table<Order>().Query();
            var some = await database.Table<Order>().Query(new { Total = 12m });
            var one = await database.Table<Order>().QuerySingle(new { Id = order.Id });
            var byKeys = await database.Table<Order>().QueryKeys([order.Id]);
            var there = await database.Table<Order>().Exists(new { Id = order.Id });
            var key = await database.Table<Invoice>().NewKey();
            var select = await database.Table<Order>().BuildSelectStatement("WHERE [Total] > @min");
            await foreach (var row in database.Table<Order>().QueryStream(new { Total = 12m }))
                Console.WriteLine(row.Id);
            //end sample
            Keep(all, some, one, byKeys, there, key, select);
        }

        public static async Task AnotherTable(IDatabase database)
        {
            //sample: AnotherTable
            var archived = await database.Table<Order>("OrderArchive", "sales").Query();
            //end sample
            Keep(archived);
        }

        #endregion

        #region Keys

        public static void GeneratedKeyInCode(IServiceCollection services, string connectionString)
        {
            //sample: GeneratedKeyInCode
            services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
                .Entity<Order>(e => e.Key(x => x.Id).Generated(new PrefixedStringKeyGenerator("ord_")));
            //end sample
        }

        public static async Task CallerKeyUse(IDatabase database)
        {
            //sample: CallerKeyUse
            var invoice = new Invoice { Id = await database.Table<Invoice>().NewKey(), Total = 10m };   // known before the insert
            await database.Table<Invoice>().Insert(invoice);
            //end sample
        }

        public static void CustomGenerator(IServiceCollection services, string connectionString)
        {
            //sample: GeneratedFromTheContainer
            services.AddSqlServerDatabase(o => o.ConnectionString = connectionString)
                .Entity<Ledger>(e => e.Key(x => x.Id).Generated<SnowflakeKeys>());
            //end sample
        }

        #endregion

        #region Connections

        public static async Task OpenASession(IDatabase database, Order order)
        {
            //sample: OpenASession
            await using var session = await database.OpenSession();
            var big = await session.Query<Order>("SELECT * FROM [Order] WHERE [Total] > @min", new { min = 10m });
            await session.Table<Order>().Insert(order);
            var connection = session.Connection;   // for the library that wants a DbConnection
            //end sample
            Keep(big, connection);
        }

        public static async Task ATransaction(IDatabase database, Order order, string customerId)
        {
            //sample: ATransaction
            await using var transaction = await database.BeginTransaction();
            await transaction.Table<Order>().Insert(order);
            await transaction.Execute("UPDATE [Customer] SET [Balance] = [Balance] - @total WHERE [Id] = @customerId", new { total = order.Total, customerId });
            await transaction.Commit();
            //end sample
        }

        public static async Task UseAConnection(IDatabase database, DbConnection connection, DbTransaction transaction, Order order)
        {
            //sample: UseAConnection
            await using var session = database.Use(connection, transaction);
            await session.Table<Order>().Insert(order);
            //end sample
        }

        public static async Task TablesToCreate(IDatabaseSession session)
        {
            //sample: TablesToCreate
            Func<IDatabaseSession, Task>[] creators =
            [
                s => s.Table<Order>().CreateTableIfRequired(),
                s => s.Table<Customer>().CreateTableIfRequired(),
            ];
            foreach (var create in creators)
                await create(session);
            //end sample
        }

        public static async Task Schema(IDatabase database)
        {
            //sample: Schema
            await using var session = await database.OpenSession();
            await session.Table<Order>().CreateTableIfRequired();
            var exists = await session.Table<Order>().TableExists();
            await session.Table<Order>("OrderArchive", "sales").DropTableIfExists();
            //end sample
            Keep(exists);
        }

        public static async Task ClosedConnection(IDatabase database, DbConnection connection)
        {
            //sample: ClosedConnection
            await using var session = database.Use(connection);
            await connection.CloseAsync();
            await session.Table<Order>().Query();   // DatabaseException: the session never reopens a closed connection
            //end sample
        }

        public static async Task AnotherConnectionsTransaction(IDatabase database, DbConnection connection, DbTransaction transactionOfAnotherConnection)
        {
            //sample: AnotherConnectionsTransaction
            await using var session = database.Use(connection, transactionOfAnotherConnection);   // ArgumentException, as soon as Use is called
            //end sample
        }

        #endregion

        #region Raw SQL

        public static async Task RawSql(IDatabase database, decimal max, string code)
        {
            //sample: RawSql
            var orders = await database.Query<Order>("SELECT * FROM [Order] WHERE [Total] > @min", new { min = 10m });   // unchanged
            var cheap = await database.Sql($"SELECT * FROM [Order] WHERE [Total] < {max}").Query<Order>();               // new: every hole is a parameter
            var part = await database.Query<Part>("SELECT * FROM [Part] WHERE [Code] = @code", new { code = new AnsiString(code) });   // new: sent as varchar
            //end sample
            Keep(orders, cheap, part);
        }

        #endregion

        #region Bulk insert

        public static async Task BulkInsertInASession(IDatabase database, List<Reading> readings)
        {
            //sample: BulkInsertInASession
            await using var session = await database.OpenSession();
            await session.Table<Reading>().BulkInsert(readings);
            //end sample
        }

        public static async Task DirectBulkInsert(RelationalCommandBuilder builder, DbConnection connection, List<Reading> readings, CancellationToken cancellationToken)
        {
            //sample: DirectBulkInsert
            var options = new DatabaseOptions { BulkInsertTimeout = TimeSpan.FromMinutes(5) };
            await builder.BulkInsert(connection, readings, options, cancellationToken);
            //end sample
        }

        #endregion

        #region Testing and fakes

        public static async Task<List<Order>> FakeTable()
        {
            //sample: FakeTable
            var orders = DispatchProxy.Create<IDatabaseTable<Order>, FakeOrderTable>();
            var database = DispatchProxy.Create<IDatabase, FakeDatabase>();
            ((FakeDatabase)(object)database).Orders = orders;

            await database.Table<Order>().Insert(new Order { Id = "ord_1" });
            var rows = await database.Table<Order>().Query();   // the order inserted above
            //end sample
            return rows;
        }

        #endregion
    }

    //sample: FakeOrderTable
    public class FakeOrderTable : DispatchProxy
    {
        public List<Order> Inserted { get; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod!.Name)
            {
                case nameof(IDatabaseTable<Order>.Insert):
                    Inserted.Add((Order)args![0]!);
                    return Task.FromResult<object?>(null);
                case nameof(IDatabaseTable<Order>.Query):
                    return Task.FromResult(Inserted.ToList());
                default:
                    throw new NotSupportedException(targetMethod.Name);
            }
        }
    }
    //end sample

    //sample: FakeDatabase
    public class FakeDatabase : DispatchProxy
    {
        public IDatabaseTable<Order> Orders { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => targetMethod!.Name == nameof(IDatabase.Table) && targetMethod.GetGenericArguments()[0] == typeof(Order)
                ? Orders
                : throw new NotSupportedException(targetMethod.Name);
    }
    //end sample

    //sample: Decorator
    public sealed class CountingDatabase(IDatabase inner) : IDatabase
    {
        public int Calls { get; private set; }

        public Task<int> Execute(string sql, object? param = null) { Calls++; return inner.Execute(sql, param); }

        public Task<List<T>> Query<T>(string sql, object? param = null) { Calls++; return inner.Query<T>(sql, param); }

        public Task<T?> QuerySingle<T>(string sql, object? param = null) { Calls++; return inner.QuerySingle<T>(sql, param); }

        public IDatabaseTable<T> Table<T>() => inner.Table<T>();

        public IDatabaseTable<T> Table<T>(string name, string? schema = null) => inner.Table<T>(name, schema);
    }
    //end sample

    /// <summary>A database over one connection, whose commands the tests read.</summary>
    internal sealed class MigrationBuilder : TestProviderCommandBuilder
    {
    }

    /// <summary>
    ///     Checks that <c>docs/migrating-to-7.md</c> and <see cref="MigrationPages"/> say the same, and runs
    ///     what a page claims where no server is needed.
    /// </summary>
    public class MigrationGuideSamplesTests
    {
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        #region The page and the code are the same text

        [Fact]
        public void Every_snippet_of_the_page_is_either_compiled_or_marked_as_6_x_text()
        {
            var unmarked = Snippets().Where(s => s.Marker is null).Select(s => $"line {s.Line}").ToList();

            Assert.Empty(unmarked);
        }

        [Fact]
        public void Every_compiled_snippet_of_the_page_has_the_lines_of_its_sample()
        {
            var source = SampleSource();
            var compiled = Snippets().Where(s => s.Marker is { } m && m.StartsWith("compiled: ", StringComparison.Ordinal)).ToList();

            Assert.NotEmpty(compiled);
            foreach (var snippet in compiled)
            {
                var name = snippet.Marker!["compiled: ".Length..];
                Assert.True(source.TryGetValue(name, out var expected), $"Line {snippet.Line} of the page names the sample '{name}', which the tests do not have.");
                Assert.True(expected!.SequenceEqual(snippet.Code), $"The snippet '{name}' (page line {snippet.Line}) differs from its sample.\nPage:\n{string.Join('\n', snippet.Code)}\nSample:\n{string.Join('\n', expected!)}");
            }
        }

        [Fact]
        public void Every_sample_is_shown_by_the_page_once()
        {
            var shown = Snippets().Where(s => s.Marker is { } m && m.StartsWith("compiled: ", StringComparison.Ordinal))
                .Select(s => s.Marker!["compiled: ".Length..]).ToList();

            Assert.Empty(SampleSource().Keys.Except(shown));
            Assert.Equal(shown.Count, shown.Distinct().Count());
        }

        private sealed record Snippet(int Line, string? Marker, string[] Code);

        private static string ProjectFolder()
        {
            for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "cl2j.Database.Tests.csproj")))
                    return directory.FullName;
            }

            throw new DirectoryNotFoundException($"No cl2j.Database.Tests project above {AppContext.BaseDirectory}.");
        }

        private static string[] Lines(string path) => File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

        //Every csharp fence of the page, with the marker comment on the line before it.
        private static List<Snippet> Snippets()
        {
            var lines = Lines(Path.Combine(ProjectFolder(), "..", "docs", "migrating-to-7.md"));
            var found = new List<Snippet>();
            for (var i = 0; i < lines.Length; i++)
            {
                if (lines[i].Trim() != "```csharp")
                    continue;

                string? marker = null;
                var before = i - 1;
                while (before >= 0 && lines[before].Trim().Length == 0)
                    before--;
                var match = before >= 0 ? Regex.Match(lines[before].Trim(), @"^<!-- (6\.x, text only|compiled: \w+) -->$") : Match.Empty;
                if (match.Success)
                    marker = match.Groups[1].Value == "6.x, text only" ? "6.x" : match.Groups[1].Value;

                var code = new List<string>();
                for (i++; lines[i].Trim() != "```"; i++)
                    code.Add(lines[i]);
                found.Add(new Snippet(i + 1, marker, Normalize(code)));
            }

            return found;
        }

        private static string[] Normalize(IEnumerable<string> lines) => lines.Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();

        //The lines between //sample: Name and //end sample, in this file.
        private static Dictionary<string, string[]> SampleSource()
        {
            var samples = new Dictionary<string, string[]>();
            string? name = null;
            var code = new List<string>();
            foreach (var line in Lines(Path.Combine(ProjectFolder(), "DocumentationSamplesTests.cs")))
            {
                var text = line.Trim();
                if (text.StartsWith("//sample: ", StringComparison.Ordinal) && name is null)
                {
                    name = text["//sample: ".Length..];
                    code.Clear();
                }
                else if (text == "//end sample" && name is not null)
                {
                    samples.Add(name, Normalize(code));
                    name = null;
                }
                else if (name is not null)
                {
                    code.Add(line);
                }
            }

            return samples;
        }

        #endregion

        #region Wiring

        [Fact]
        public async Task The_wiring_samples_register_a_default_database_and_two_named_ones()
        {
            var services = new ServiceCollection();
            MigrationPages.NamedDatabases(services, "Server=a;Database=x", "Server=b;Database=x", "Host=c;Database=x");
            services.AddSingleton<ReportService>();
            await using var provider = services.BuildServiceProvider();

            var primary = provider.GetRequiredService<IDatabase>();
            var replica = provider.GetRequiredKeyedService<IDatabase>("replica");
            var reporting = provider.GetRequiredKeyedService<IDatabase>("reporting");

            Assert.IsType<SqlServerDatabase>(primary);
            Assert.IsType<SqlServerDatabase>(replica);
            Assert.NotSame(primary, replica);
            Assert.IsType<PostgreSqlDatabase>(reporting);
            Assert.NotNull(provider.GetRequiredService<ReportService>());
        }

        [Fact]
        public void The_single_registration_sample_registers_the_database()
        {
            var services = new ServiceCollection();
            MigrationPages.Wiring(services, "Server=a;Database=x");
            using var provider = services.BuildServiceProvider();

            Assert.IsType<SqlServerDatabase>(provider.GetRequiredService<IDatabase>());
        }

        [Fact]
        public void A_hand_built_database_takes_a_command_builder_as_the_page_says()
        {
            var database = MigrationPages.HandBuilt("Server=a;Database=x", new DatabaseOptions(), Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);

            Assert.IsType<SqlServerDatabase>(database);
        }

        [Fact]
        public void The_three_argument_constructors_and_the_static_registration_are_gone()
        {
            Assert.Null(typeof(SqlServerDatabase).GetConstructor([typeof(string), typeof(DatabaseOptions), typeof(ILogger)]));
            Assert.Null(typeof(PostgreSqlDatabase).GetConstructor([typeof(string), typeof(DatabaseOptions), typeof(ILogger)]));
            Assert.Null(typeof(SqlServerDatabase).Assembly.GetType("cl2j.Database.SqlServer.SqlServer"));
            Assert.Null(typeof(IDatabase).Assembly.GetType("cl2j.Database.CommandBuilders.CommandBuilderFactory"));
            Assert.Null(typeof(DatabaseExtensions).GetMethod("UseDatabase"));
        }

        #endregion

        #region Entity calls

        [Fact]
        public async Task The_entity_call_samples_send_one_statement_each_through_the_table_view()
        {
            var connection = new RecordingDbConnection();
            var database = new SingleConnectionDatabase(new MigrationBuilder(), connection);

            await MigrationPages.EntityCalls(database, new Order { Id = "ord_1", Total = 5m });
            await MigrationPages.AnotherTable(database);

            var text = connection.Commands.Select(c => c.CommandText).ToList();
            Assert.Contains(text, t => t.StartsWith("INSERT INTO `Order`", StringComparison.Ordinal));
            Assert.Contains(text, t => t.StartsWith("UPDATE `Order`", StringComparison.Ordinal));
            Assert.Contains(text, t => t.StartsWith("DELETE FROM `Order`", StringComparison.Ordinal));
            Assert.Contains(text, t => t.Contains("`OrderArchive`", StringComparison.Ordinal));
        }

        private static readonly string[] RemovedEntityMembers = ["Insert", "Update", "DeleteKey", "QueryKeys", "Exists", "NewKey", "BuildSelectStatement"];

        private static readonly string[] KeptMembers = ["Query", "QuerySingle", "QueryStream", "Execute", "Sql", "OpenSession", "BeginTransaction", "Use"];

        [Fact]
        public void No_entity_member_is_left_on_the_database_and_the_string_forms_are_kept()
        {
            var members = typeof(IDatabase).GetMethods().Select(m => m.Name).ToHashSet();

            foreach (var name in RemovedEntityMembers)
                Assert.DoesNotContain(name, members);
            foreach (var name in KeptMembers)
                Assert.Contains(name, members);
        }

        [Fact]
        public void Every_raw_SQL_overload_takes_the_text_first_so_that_default_cannot_bind_to_a_token()
        {
            foreach (var method in typeof(IDatabase).GetMethods().Where(m => m.Name is "Query" or "QuerySingle" or "QueryStream" or "Execute"))
                Assert.Equal(typeof(string), method.GetParameters()[0].ParameterType);
        }

        [Fact]
        public async Task A_default_where_the_text_belongs_fails_when_the_stream_is_enumerated()
        {
            var database = new SingleConnectionDatabase(new MigrationBuilder(), new RecordingDbConnection());
#pragma warning disable xUnit1051 // the call under test is the one with a bare default
            var stream = database.QueryStream<Order>(default!);
#pragma warning restore xUnit1051

            var thrown = await Assert.ThrowsAsync<ArgumentNullException>(async () =>
            {
                await foreach (var _ in stream.WithCancellation(Token))
                {
                }
            });

            Assert.Equal("sql", thrown.ParamName);
        }

        #endregion

        #region Keys

        [Fact]
        public async Task The_prefixed_key_in_code_makes_a_prefix_and_a_version_7_guid_in_N_form()
        {
            var services = new ServiceCollection();
            MigrationPages.GeneratedKeyInCode(services, "Server=a;Database=x");
            await using var provider = services.BuildServiceProvider();

            var key = await provider.GetRequiredService<IDatabase>().Table<Order>().NewKey<string>(Token);

            AssertPrefixedVersion7("ord_", key);
        }

        [Fact]
        public async Task The_key_generator_named_on_the_attribute_generates_on_insert()
        {
            var connection = new RecordingDbConnection();
            var database = new SingleConnectionDatabase(new MigrationBuilder(), connection);
            var shipment = new Shipment { Id = "set-before", Weight = 3m };

            await database.Table<Shipment>().Insert(shipment, Token);

            AssertPrefixedVersion7("shp_", shipment.Id);
        }

        [Fact]
        public async Task A_caller_key_is_sent_as_set_and_NewKey_makes_the_value()
        {
            var connection = new RecordingDbConnection();
            var database = new SingleConnectionDatabase(new MigrationBuilder(), connection);

            await MigrationPages.CallerKeyUse(database);

            var command = Assert.Single(connection.Commands);
            var id = (string)command.Parameters.Cast<DbParameter>().Single(p => p.ParameterName.Contains("Id", StringComparison.Ordinal)).Value!;
            AssertPrefixedVersion7("inv_", id);
        }

        [Fact]
        public async Task A_generator_named_in_code_from_the_container_makes_long_keys()
        {
            var services = new ServiceCollection();
            MigrationPages.CustomGenerator(services, "Server=a;Database=x");
            await using var provider = services.BuildServiceProvider();
            var table = provider.GetRequiredService<IDatabase>().Table<Ledger>();

            var first = await table.NewKey<long>(Token);
            var second = await table.NewKey<long>(Token);

            Assert.Equal(first + 1, second);
        }

        [Fact]
        public void The_plain_key_sample_is_a_key_declared_with_IsKey()
        {
            var attribute = typeof(Customer).GetProperty(nameof(Customer.Id))!.GetCustomAttribute<ColumnAttribute>()!;

            Assert.True(attribute.IsKey);
            Assert.Equal(KeySource.Default, attribute.KeySource);
        }

        [Fact]
        public void The_6_x_key_kinds_are_gone()
        {
            var column = typeof(ColumnAttribute);

            Assert.Null(column.GetProperty("Key"));
            Assert.Null(column.GetProperty("KeyPrefix"));
            Assert.Null(typeof(IDatabase).Assembly.GetType("cl2j.Database.DataAnnotations.KeyType"));
            Assert.Null(typeof(IDatabase).Assembly.GetType("cl2j.Database.CommandBuilders.IIdentifierGenerator"));
        }

        private static void AssertPrefixedVersion7(string prefix, string key)
        {
            Assert.StartsWith(prefix, key, StringComparison.Ordinal);
            var digits = key[prefix.Length..];
            Assert.Matches("^[0-9a-f]{32}$", digits);
            Assert.Equal('7', digits[12]);
        }

        #endregion

        #region Connections

        [Fact]
        public async Task A_session_over_a_closed_connection_throws_a_DatabaseException_and_leaves_it_closed()
        {
            var connection = new RecordingDbConnection();
            var database = new SingleConnectionDatabase(new MigrationBuilder(), connection);

            await Assert.ThrowsAsync<DatabaseException>(() => MigrationPages.ClosedConnection(database, connection));

            Assert.Equal(ConnectionState.Closed, connection.State);
        }

        [Fact]
        public async Task Use_refuses_a_transaction_of_another_connection_with_an_ArgumentException()
        {
            var connection = new RecordingDbConnection();
            var other = new RecordingDbConnection();
            var database = new SingleConnectionDatabase(new MigrationBuilder(), connection);

            await Assert.ThrowsAsync<ArgumentException>(() => MigrationPages.AnotherConnectionsTransaction(database, connection, new RecordingTransaction(other)));
        }

        [Fact]
        public async Task The_session_samples_run_on_the_connection_of_the_session()
        {
            var connection = new RecordingDbConnection();
            var database = new SingleConnectionDatabase(new MigrationBuilder(), connection);

            await MigrationPages.OpenASession(database, new Order { Id = "ord_2", Total = 1m });
            await MigrationPages.UseAConnection(database, connection, new RecordingTransaction(connection), new Order { Id = "ord_3", Total = 1m });
            await MigrationPages.Schema(database);
            await using (var session = database.Use(connection))
                await MigrationPages.TablesToCreate(session);

            var text = connection.Commands.Select(c => c.CommandText).ToList();
            Assert.Contains(text, t => t.StartsWith("SELECT * FROM [Order]", StringComparison.Ordinal));
            Assert.Equal(2, text.Count(t => t.StartsWith("INSERT INTO `Order`", StringComparison.Ordinal)));
            Assert.Contains(text, t => t.Contains("CREATE TABLE", StringComparison.OrdinalIgnoreCase) || t.Contains("information_schema", StringComparison.OrdinalIgnoreCase) || t.Contains("INFORMATION_SCHEMA", StringComparison.Ordinal));
        }

        [Fact]
        public async Task A_fake_database_hands_out_a_fake_table_and_no_server_is_needed()
        {
            var rows = await MigrationPages.FakeTable();

            Assert.Equal(["ord_1"], rows.Select(o => o.Id));
        }

        [Fact]
        public void The_table_members_are_plain_interface_members_with_no_default_implementation()
        {
            foreach (var type in new[] { typeof(IDatabase), typeof(IDatabaseSession) })
            {
                var tables = type.GetMethods().Where(m => m.Name == "Table").ToList();

                Assert.Equal(2, tables.Count);
                Assert.All(tables, m => Assert.True(m.IsAbstract, $"{type.Name}.{m.Name}"));
                Assert.All(tables, m => Assert.Equal(typeof(IDatabaseTable<>), m.ReturnType.GetGenericTypeDefinition()));
            }
        }

        [Fact]
        public void Nothing_public_returns_the_class_of_the_table_view()
        {
            var exposed = typeof(IDatabase).Assembly.GetExportedTypes()
                .SelectMany(t => t.GetMembers())
                .Select(m => m switch
                {
                    MethodInfo method => method.ReturnType,
                    PropertyInfo property => property.PropertyType,
                    _ => typeof(void),
                })
                .Where(t => t.IsGenericType && t.GetGenericTypeDefinition() == typeof(DatabaseTable<>));

            Assert.Empty(exposed);
        }

        [Fact]
        public async Task A_decorator_or_fake_that_implements_the_raw_SQL_members_only_has_no_sessions()
        {
            IDatabase database = new RawSqlOnly();

            await Assert.ThrowsAsync<NotSupportedException>(() => database.OpenSession(Token));
            await Assert.ThrowsAsync<NotSupportedException>(() => database.BeginTransaction(cancellationToken: Token));
            Assert.Throws<NotSupportedException>(() => database.Use(new RecordingDbConnection()));
        }

        private sealed class RawSqlOnly : IDatabase
        {
            public IDatabaseTable<T> Table<T>() => throw new NotSupportedException();

            public IDatabaseTable<T> Table<T>(string name, string? schema = null) => throw new NotSupportedException();

            public Task<int> Execute(string sql, object? param = null) => Task.FromResult(0);

            public Task<List<T>> Query<T>(string sql, object? param = null) => Task.FromResult(new List<T>());

            public Task<T?> QuerySingle<T>(string sql, object? param = null) => Task.FromResult(default(T));
        }

        #endregion

        #region Raw SQL

        [Fact]
        public async Task The_raw_SQL_sample_runs_all_three_forms()
        {
            var connection = new RecordingDbConnection();
            var database = new SingleConnectionDatabase(new MigrationBuilder(), connection);

            await MigrationPages.RawSql(database, 20m, "code-007");

            Assert.Equal(3, connection.Commands.Count);
            Assert.Equal("SELECT * FROM [Order] WHERE [Total] > @min", connection.Commands[0].CommandText);
            Assert.Equal("SELECT * FROM [Order] WHERE [Total] < @p0", connection.Commands[1].CommandText);
        }

        #endregion

        #region The final state of the surface

        [Fact]
        public void A_caller_key_without_a_generator_is_read_strictly_and_one_with_a_generator_as_optional()
        {
            var formatter = new MigrationBuilder().DatabaseFormatter;

            Assert.Contains("|Id=Id:S", RuntimeRowReader.Shape(TableDescriptorFactory.Create(typeof(CallerCounter), formatter)), StringComparison.Ordinal);
            Assert.Contains("|Id=Id:O", RuntimeRowReader.Shape(TableDescriptorFactory.Create(typeof(Invoice), formatter)), StringComparison.Ordinal);
            Assert.Contains("|Id=Id:O", RuntimeRowReader.Shape(TableDescriptorFactory.Create(typeof(Shipment), formatter)), StringComparison.Ordinal);
        }

        [Fact]
        public async Task A_null_text_is_refused_by_the_raw_operations_of_a_database_and_a_session_naming_sql()
        {
            var connection = new RecordingDbConnection();
            var database = new SingleConnectionDatabase(new MigrationBuilder(), connection);
            await using var session = database.Use(connection);

            Assert.Equal("sql", (await Assert.ThrowsAsync<ArgumentNullException>(() => database.Query<Order>(null!))).ParamName);
            Assert.Equal("sql", (await Assert.ThrowsAsync<ArgumentNullException>(() => database.QuerySingle<Order>(null!))).ParamName);
            Assert.Equal("sql", (await Assert.ThrowsAsync<ArgumentNullException>(() => database.Execute(null!))).ParamName);
            Assert.Equal("sql", (await Assert.ThrowsAsync<ArgumentNullException>(() => session.Query<Order>(null!, cancellationToken: Token))).ParamName);
            Assert.Equal("sql", (await Assert.ThrowsAsync<ArgumentNullException>(() => session.QuerySingle<Order>(null!, cancellationToken: Token))).ParamName);
            Assert.Equal("sql", (await Assert.ThrowsAsync<ArgumentNullException>(() => session.Execute(null!, cancellationToken: Token))).ParamName);
            Assert.Empty(connection.Commands);
        }

        [Fact]
        public void A_null_or_default_argument_binds_to_the_table_member_of_the_command_builder_and_fails()
        {
#pragma warning disable CA1859 // the interface is what the guide talks about
            ICommandBuilder builder = new MigrationBuilder();
#pragma warning restore CA1859

            Assert.ThrowsAny<Exception>(() => builder.GetInsertStatement(null!));
            Assert.ThrowsAny<Exception>(() => builder.GetInsertStatement(default!));
            Assert.ThrowsAny<Exception>(() => builder.GetQueryStatement(default!, default!));
        }

        [Fact]
        public void Nothing_on_the_command_builder_takes_a_type_in_place_of_a_table()
        {
            var statements = typeof(ICommandBuilder).GetMethods().Where(m => m.Name.StartsWith("Get", StringComparison.Ordinal) && m.Name.EndsWith("Statement", StringComparison.Ordinal)).ToList();

            Assert.Equal(11, statements.Count);
            Assert.All(statements, m => Assert.Equal(typeof(TableDescriptor), m.GetParameters()[0].ParameterType));
        }

        #endregion

        #region Bulk insert

        [Fact]
        public async Task The_bulk_insert_samples_write_through_the_builder_with_the_options_they_are_given()
        {
            var connection = new RecordingDbConnection();
            var builder = new MigrationBuilder();
            var database = new SingleConnectionDatabase(builder, connection);
            var readings = new List<Reading> { new() { Id = 1, Sensor = "a", Value = 2 } };

            await MigrationPages.BulkInsertInASession(database, readings);
            await MigrationPages.DirectBulkInsert(builder, connection, readings, Token);

            Assert.Equal(readings.Count, builder.LastBulk!.Rows.Rows.Count);
        }

        [Fact]
        public async Task The_builder_refuses_a_bulk_insert_without_options()
        {
            var builder = new MigrationBuilder();

            await Assert.ThrowsAsync<ArgumentNullException>(() => builder.BulkInsert(new RecordingDbConnection(), new List<Reading>(), null!, Token));
        }

        [Fact]
        public void A_builder_that_re_implements_the_interface_member_is_called_through_the_interface()
        {
            var map = typeof(TracedSqlServerBuilder).GetInterfaceMap(typeof(ICommandBuilder));
            var index = Array.FindIndex(map.InterfaceMethods, m => m.Name == nameof(ICommandBuilder.BulkInsert));

            Assert.Equal(typeof(TracedSqlServerBuilder), map.TargetMethods[index].DeclaringType);
            Assert.Equal(5, map.InterfaceMethods[index].GetParameters().Length);
            Assert.Equal(typeof(DatabaseOptions), map.InterfaceMethods[index].GetParameters()[2].ParameterType);
        }

        [Fact]
        public void The_provider_samples_override_what_the_base_class_offers()
        {
            Assert.NotNull(typeof(AuditedSqlServerBuilder).GetMethod(nameof(RelationalCommandBuilder.GetInsertStatement), [typeof(TableDescriptor)])!.GetBaseDefinition());
            Assert.Equal(typeof(RowByRowBuilder), typeof(RowByRowBuilder).GetMethod("WriteBulkAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.DeclaringType);
            Assert.NotNull(new RowByRowBuilder());
            Assert.NotNull(new AuditedSqlServerBuilder());
        }

        #endregion
    }
}
