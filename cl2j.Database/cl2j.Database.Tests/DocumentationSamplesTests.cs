using System.Data;
using System.Data.Common;
using System.Transactions;
using cl2j.Database.Configuration;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using cl2j.Database.Keys;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Descriptors;
using cl2j.Database.MySql;
using Microsoft.Extensions.DependencyInjection;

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
    ///     What the samples of <c>queries.md</c> and <c>sessions.md</c> do where a server is not needed: the
    ///     text and parameters a <c>Sql(...)</c> sample renders to, the holes the pages say are refused or
    ///     accepted, and a <c>Use</c> session over a connection that talks to nothing. The samples themselves
    ///     run against SQL Server, in <c>PageSamplesRunTests</c> of the integration tests.
    /// </summary>
    public class DocumentationSamplesTests
    {
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        //A sample of implementing-a-provider.md says which of two wins for a bool.
        private sealed class Flagged
        {
            public int Id { get; set; }

            public bool Active { get; set; }
        }

        [Fact]
        public void The_mapper_of_the_provider_page_lets_a_handler_registered_for_bool_win()
        {
            static string CreateTable(Action<IDatabaseBuilder> register)
            {
                var services = new ServiceCollection();
                register(services.AddMySqlDatabase(o => o.ConnectionString = "Server=localhost;Database=app",
                    _ => new Pages.ProvidersImplementingAProvider.FlagsCommandBuilder()));

                using var provider = services.BuildServiceProvider();
                _ = provider.GetRequiredService<IDatabase>();
                var builder = provider.GetRequiredService<ICommandBuilder>();

                return builder.GetCreateTableStatement(TableDescriptorFactory.Create(typeof(Flagged), builder.DatabaseFormatter)).Text;
            }

            Assert.Contains("number(1)", CreateTable(_ => { }));
            Assert.DoesNotContain("number(1)", CreateTable(b => b.AddTypeHandler<bool, string>(v => v ? "Y" : "N", v => v == "Y")));
        }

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
                Assert.Equal(typeof(int?), parameter.Column!.Property.PropertyType);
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
                Assert.Equal(typeof(AnsiString?), parameter.Column!.Property.PropertyType);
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

    [Table("Parcel")]
    public sealed class Parcel
    {
        //sample: PrefixedKeyOnTheAttribute
        [Column(Name = "Id", KeyPrefix = "prc_", KeyOrdering = KeyOrdering.Random, Length = 40)]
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

    //sample: SharedLibrary
    public sealed class OrderReader(IDatabase database)
    {
        public Task<List<Order>> All() => database.Table<Order>().Query();
    }

    public static class OrderingRegistration
    {
        public static IDatabaseBuilder AddOrdering(this IDatabaseBuilder builder)
        {
            var name = builder.Name;
            builder.MapTable<Order>("Orders", "sales");
            builder.Services.AddSingleton(provider => new OrderReader(name is null
                ? provider.GetRequiredService<IDatabase>()
                : provider.GetRequiredKeyedService<IDatabase>(name)));
            return builder;
        }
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

        public static void SharedLibraryHost(IServiceCollection services, string connectionString)
        {
            //sample: SharedLibraryHost
            services.AddSqlServerDatabase("orders", o => o.ConnectionString = connectionString).AddOrdering();
            //end sample
        }

        public static void ReplicaFromConfiguration(IServiceCollection services)
        {
            //sample: ReplicaFromConfiguration
            services.AddSqlServerDatabase((provider, o) => o.ConnectionString = provider.GetRequiredService<IConfiguration>().GetConnectionString("Primary"));
            services.AddSqlServerDatabase("replica", (provider, o) =>
            {
                var configuration = provider.GetRequiredService<IConfiguration>();
                o.ConnectionString = configuration.GetConnectionString("Replica") ?? configuration.GetConnectionString("Primary");
            });
            //end sample
        }

        public static void PlaceholderConnectionString(IServiceCollection services)
        {
            //sample: PlaceholderConnectionString
            services.PostConfigure<DatabaseOptions>("orders", o => o.ConnectionString ??= "Server=localhost;Database=unused");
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
                .Entity<Order>(e => e.Key(x => x.Id).Prefixed("ord_", KeyOrdering.Random));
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

        public static async Task AmbientScope(IDatabase database, Order order, string customerId)
        {
            //sample: AmbientScope
            using var scope = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled);
            await database.Table<Order>().Insert(order);
            await database.Execute("UPDATE [Customer] SET [Balance] = [Balance] - @total WHERE [Id] = @customerId", new { total = order.Total, customerId });
            scope.Complete();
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

        public Task<int> Execute(string sql, object? param = null, CancellationToken cancellationToken = default) { Calls++; return inner.Execute(sql, param, cancellationToken); }

        public Task<List<T>> Query<T>(string sql, object? param = null, CancellationToken cancellationToken = default) { Calls++; return inner.Query<T>(sql, param, cancellationToken); }

        public Task<T?> QuerySingle<T>(string sql, object? param = null, CancellationToken cancellationToken = default) { Calls++; return inner.QuerySingle<T>(sql, param, cancellationToken); }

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
                //A using directive is for the reader: the sample has the usings of its file.
                found.Add(new Snippet(i + 1, marker, Normalize(code.Where(l => !Regex.IsMatch(l.Trim(), @"^using\s+[\w.]+;$")))));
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
        public async Task The_shared_library_sample_resolves_the_database_it_was_chained_on()
        {
            var services = new ServiceCollection();
            MigrationPages.SharedLibraryHost(services, "Server=a;Database=x");
            var unnamed = new ServiceCollection();
            unnamed.AddSqlServerDatabase(o => o.ConnectionString = "Server=a;Database=x").AddOrdering();
            await using var provider = services.BuildServiceProvider();
            await using var other = unnamed.BuildServiceProvider();

            Assert.NotNull(provider.GetRequiredService<OrderReader>());
            Assert.NotNull(other.GetRequiredService<OrderReader>());
        }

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
        public void The_replica_sample_reads_the_configuration_when_the_database_is_resolved()
        {
            var services = new ServiceCollection();
            var configuration = new ConfigurationManager();
            services.AddSingleton<IConfiguration>(configuration);
            MigrationPages.ReplicaFromConfiguration(services);
            configuration["ConnectionStrings:Primary"] = "Server=a;Database=x";
            using var provider = services.BuildServiceProvider();

            Assert.IsType<SqlServerDatabase>(provider.GetRequiredService<IDatabase>());
            Assert.IsType<SqlServerDatabase>(provider.GetRequiredKeyedService<IDatabase>("replica"));
            var options = provider.GetRequiredService<IOptionsMonitor<DatabaseOptions>>();
            Assert.Equal("Server=a;Database=x", options.Get("replica").ConnectionString);

            configuration["ConnectionStrings:Replica"] = "Server=b;Database=x";
            using var later = services.BuildServiceProvider();
            Assert.Equal("Server=b;Database=x", later.GetRequiredService<IOptionsMonitor<DatabaseOptions>>().Get("replica").ConnectionString);
        }

        [Fact]
        public async Task A_named_database_with_no_connection_string_stops_the_host_unless_it_has_a_placeholder()
        {
            using var stopped = new HostBuilder().ConfigureServices(s => s.AddSqlServerDatabase("orders", _ => { })).Build();
            await Assert.ThrowsAsync<OptionsValidationException>(() => stopped.StartAsync(Token));

            using var host = new HostBuilder().ConfigureServices(s =>
            {
                s.AddSqlServerDatabase("orders", _ => { });
                MigrationPages.PlaceholderConnectionString(s);
            }).Build();
            await host.StartAsync(Token);
            Assert.NotNull(host.Services.GetRequiredKeyedService<IDatabase>("orders"));
            await host.StopAsync(Token);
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
        public async Task The_prefixed_key_in_code_makes_the_prefix_and_a_random_guid_in_N_form_as_6x_did()
        {
            var services = new ServiceCollection();
            MigrationPages.GeneratedKeyInCode(services, "Server=a;Database=x");
            await using var provider = services.BuildServiceProvider();

            var key = await provider.GetRequiredService<IDatabase>().Table<Order>().NewKey<string>(Token);

            AssertPrefixedRandom("ord_", key);
        }

        [Fact]
        public async Task The_prefix_on_the_attribute_generates_on_insert_with_the_random_digits_it_asks_for()
        {
            var connection = new RecordingDbConnection();
            var database = new SingleConnectionDatabase(new MigrationBuilder(), connection);
            var parcel = new Parcel { Id = "set-before", Weight = 3m };

            await database.Table<Parcel>().Insert(parcel, Token);

            AssertPrefixedRandom("prc_", parcel.Id);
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
            //KeyPrefix is back in 7.0, as a generated string key: PrefixedKeyTests.
            Assert.Null(typeof(IDatabase).Assembly.GetType("cl2j.Database.DataAnnotations.KeyType"));
            Assert.Null(typeof(IDatabase).Assembly.GetType("cl2j.Database.CommandBuilders.IIdentifierGenerator"));
        }

        private static void AssertPrefixedRandom(string prefix, string key)
        {
            Assert.StartsWith(prefix, key, StringComparison.Ordinal);
            var digits = key[prefix.Length..];
            Assert.Matches("^[0-9a-f]{32}$", digits);
            Assert.Equal('4', digits[12]);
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
        public async Task The_decorator_of_the_page_forwards_its_calls_and_its_table_views()
        {
            var connection = new RecordingDbConnection();
            var counting = new CountingDatabase(new SingleConnectionDatabase(new MigrationBuilder(), connection));

            await counting.Execute("DELETE FROM [Order]", cancellationToken: Token);
            await counting.Query<Order>("SELECT [Id] FROM [Order]", cancellationToken: Token);
            await counting.QuerySingle<Order>("SELECT [Total] FROM [Order]", cancellationToken: Token);
            await counting.Table<Order>().Query(Token);
            await counting.Table<Order>("OrderArchive").Query(Token);

            //The raw SQL calls are counted; the table views are those of the database it wraps.
            Assert.Equal(3, counting.Calls);
            var text = connection.Commands.Select(c => c.CommandText).ToList();
            Assert.Equal(5, text.Count);
            Assert.Equal(["DELETE FROM [Order]", "SELECT [Id] FROM [Order]", "SELECT [Total] FROM [Order]"], text[..3]);
            Assert.Contains("OrderArchive", text[4]);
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

            public Task<int> Execute(string sql, object? param = null, CancellationToken cancellationToken = default) => Task.FromResult(0);

            public Task<List<T>> Query<T>(string sql, object? param = null, CancellationToken cancellationToken = default) => Task.FromResult(new List<T>());

            public Task<T?> QuerySingle<T>(string sql, object? param = null, CancellationToken cancellationToken = default) => Task.FromResult(default(T));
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

            Assert.Equal("sql", (await Assert.ThrowsAsync<ArgumentNullException>(() => database.Query<Order>(null!, null, Token))).ParamName);
            Assert.Equal("sql", (await Assert.ThrowsAsync<ArgumentNullException>(() => database.QuerySingle<Order>(null!, null, Token))).ParamName);
            Assert.Equal("sql", (await Assert.ThrowsAsync<ArgumentNullException>(() => database.Execute(null!, null, Token))).ParamName);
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

            Assert.Throws<ArgumentNullException>(() => builder.GetInsertStatement(null!));
            Assert.Throws<ArgumentNullException>(() => builder.GetInsertStatement(default!));
            Assert.Throws<ArgumentNullException>(() => builder.GetQueryStatement(default!, default!));
        }

        //A table, or what an upsert is written from, which carries one.
        private static readonly Type[] TableParameters = [typeof(TableDescriptor), typeof(UpsertDescriptor)];

        [Fact]
        public void Nothing_on_the_command_builder_takes_a_type_in_place_of_a_table()
        {
            var statements = typeof(ICommandBuilder).GetMethods().Where(m => m.Name.StartsWith("Get", StringComparison.Ordinal) && m.Name.EndsWith("Statement", StringComparison.Ordinal)).ToList();

            Assert.Equal(14, statements.Count);
            Assert.All(statements, m => Assert.Contains(m.GetParameters()[0].ParameterType, TableParameters));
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

namespace cl2j.Database.Tests.DocumentationSamples.Pages
{
    using System.Reflection;
    using System.Text.RegularExpressions;
    using Microsoft.Extensions.DependencyInjection;

    /// <summary>
    ///     Checks every page of the Database documentation against the code that runs it. A C# fence of a page
    ///     is preceded by <c>&lt;!-- compiled: Name --&gt;</c>; the tests hold the same text between
    ///     <c>//sample: Name</c> and <c>//end sample</c>, compiled with the library. Most samples are in the
    ///     generated region at the end of the SQL Server integration tests (a method per statement sample,
    ///     run there in the order of the page), the others are written by hand next to the tests that run
    ///     them, in this file or in the PostgreSQL and MySQL integration tests.
    ///     A sample that cannot run without a server says so in its marker: <c>Name, not run: reason</c>.
    /// </summary>
    public class PageSamplesTests
    {
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        private const string Regenerate = "A generated sample is written from its page: run node .github/scripts/generate-doc-samples.mjs at the root of the repository. A sample written by hand is changed with its page.";

        private sealed record Fence(string Page, int Line, string Name, string? NotRun, string[] Code);

        private static readonly string[] Integration =
        [
            "cl2j.Database.IntegrationTests", "cl2j.Database.PostgreSql.IntegrationTests", "cl2j.Database.DerivedMySql.IntegrationTests", "cl2j.Database.MySql.IntegrationTests",
            "cl2j.Database.SqlServer.Maintenance.IntegrationTests"
        ];

        private static string DatabaseFolder()
        {
            for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "cl2j.Database.Tests", "cl2j.Database.Tests.csproj")))
                    return directory.FullName;
            }

            throw new DirectoryNotFoundException($"No cl2j.Database folder above {AppContext.BaseDirectory}.");
        }

        private static string[] Lines(string path) => File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

        private static string[] Normalize(IEnumerable<string> lines) => lines.Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();

        private static IEnumerable<string> PageFiles()
        {
            var folder = DatabaseFolder();
            yield return Path.Combine(folder, "README.md");
            foreach (var file in Directory.GetFiles(Path.Combine(folder, "docs"), "*.md", SearchOption.AllDirectories))
                yield return file;
            foreach (var provider in new[] { "MySql", "PostgreSql", "SqlServer", "SqlServer.Maintenance" })
                yield return Path.Combine(folder, $"cl2j.Database.{provider}", "README.md");
        }

        private static bool IsGuide(string file) => Path.GetFileName(file) == "migrating-to-7.md";

        private static string Relative(string file) => Path.GetRelativePath(DatabaseFolder(), file).Replace('\\', '/');

        //Every C# fence of the pages, the guide excluded: a fence with no marker has a null Name.
        private static List<Fence> Fences(bool guide)
        {
            var found = new List<Fence>();
            foreach (var file in PageFiles().Where(f => IsGuide(f) == guide))
            {
                var lines = Lines(file);
                for (var i = 0; i < lines.Length; i++)
                {
                    var tag = lines[i].Trim();
                    if (tag is not ("```cs" or "```csharp"))
                        continue;

                    var before = i - 1;
                    while (before >= 0 && lines[before].Trim().Length == 0)
                        before--;
                    var match = before >= 0 ? Regex.Match(lines[before].Trim(), @"^<!-- compiled: (\w+)(?:, not run: (.+))? -->$") : Match.Empty;
                    var start = i + 1;
                    var code = new List<string>();
                    for (i++; lines[i].Trim() != "```"; i++)
                        code.Add(lines[i]);
                    found.Add(new Fence(Relative(file), start, match.Success ? match.Groups[1].Value : "", match.Success && match.Groups[2].Success ? match.Groups[2].Value : null,
                        Normalize(code.Where(l => !Regex.IsMatch(l.Trim(), @"^using\s+[\w.]+;$")))));
                }
            }

            return found;
        }

        //The lines between //sample: Name and //end sample, in the tests that hold samples.
        private static Dictionary<string, string[]> Samples()
        {
            var folder = DatabaseFolder();
            var files = new[] { Path.Combine(folder, "cl2j.Database.Tests", "DocumentationSamplesTests.cs") }
                .Concat(Integration.Select(p => Path.Combine(folder, p, "DocumentationSamplesTests.cs")).Where(File.Exists));
            var samples = new Dictionary<string, string[]>();
            foreach (var file in files)
            {
                string? name = null;
                var code = new List<string>();
                foreach (var line in Lines(file))
                {
                    var text = line.Trim();
                    if (text.StartsWith("//sample: ", StringComparison.Ordinal) && name is null)
                    {
                        name = text["//sample: ".Length..];
                        code.Clear();
                    }
                    else if (text == "//end sample" && name is not null)
                    {
                        samples.Add(name, Normalize(code.Where(l => !Regex.IsMatch(l.Trim(), @"^using\s+[\w.]+;$"))));
                        name = null;
                    }
                    //A line ending with //stated checks a statement of the page and is not a line of it.
                    else if (name is not null && !text.EndsWith(" //stated", StringComparison.Ordinal))
                    {
                        code.Add(line);
                    }
                }
            }

            return samples;
        }

        [Fact]
        public void Every_C_sharp_fence_of_a_page_is_compiled_and_has_its_marker()
        {
            var unmarked = Fences(guide: false).Where(f => f.Name.Length == 0).Select(f => $"{f.Page}:{f.Line}").ToList();

            Assert.Empty(unmarked);
        }

        [Fact]
        public void Every_fence_of_a_page_has_the_lines_of_its_sample()
        {
            var samples = Samples();
            var fences = Fences(guide: false);

            Assert.NotEmpty(fences);
            foreach (var fence in fences)
            {
                Assert.True(samples.TryGetValue(fence.Name, out var expected), $"{fence.Page}:{fence.Line} names the sample '{fence.Name}', which the tests do not have. {Regenerate}");
                Assert.True(expected!.SequenceEqual(fence.Code), $"The fence '{fence.Name}' ({fence.Page}:{fence.Line}) differs from its sample. {Regenerate}\nPage:\n{string.Join('\n', fence.Code)}\nSample:\n{string.Join('\n', expected!)}");
            }
        }

        [Fact]
        public void Every_sample_is_shown_by_one_fence_of_one_page()
        {
            var shown = Fences(guide: false).Select(f => f.Name).ToList();
            var guideShown = Lines(Path.Combine(DatabaseFolder(), "docs", "migrating-to-7.md"))
                .Select(l => Regex.Match(l.Trim(), @"^<!-- compiled: (\w+) -->$")).Where(m => m.Success).Select(m => m.Groups[1].Value);

            var all = shown.Concat(guideShown).ToList();

            Assert.Empty(Samples().Keys.Except(all));
            Assert.Equal(all.Count, all.Distinct().Count());
        }

        //The registrations of the other providers are only compiled against the SQL Server tests of the pages, so they are
        //run here: a registration builds nothing and reaches no server.
        [Fact]
        public async Task The_registration_samples_of_the_pages_that_name_another_provider_run()
        {
            var samples = typeof(PageSamplesTests).Assembly.GetTypes()
                .Where(t => t.Namespace is not null && t.Namespace.StartsWith("cl2j.Database.Tests.DocumentationSamples.Pages.", StringComparison.Ordinal) && t is { IsAbstract: true, IsSealed: true, Name: "Samples" })
                .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
                .ToList();

            foreach (var method in samples)
            {
                var arguments = method.GetParameters()
                    .Select(p => p.ParameterType == typeof(IServiceCollection) ? new ServiceCollection() : (object)"Server=a;Database=x")
                    .ToArray();
                await (Task)method.Invoke(null, arguments)!;
            }

            Assert.NotEmpty(samples);
        }

        //The names 6.x had and 7.0 removed, as patterns: a page names none of them, except on a line that says <!-- changed in 7.0 -->.
        [Theory]
        [InlineData(@"\bKeyType\b")]
        [InlineData(@"\bIIdentifierGenerator\b")]
        [InlineData(@"\bIdentifierGenerator\b")]
        [InlineData(@"GuidIdentifierGenerator")]
        [InlineData(@"UseDatabase")]
        [InlineData(@"CommandBuilderFactory")]
        [InlineData(@"ConnectionExtensions")]
        [InlineData(@"DatabaseTableExtensions")]
        [InlineData(@"ColumnAtribute")]
        [InlineData(@"IsSuppliedByTheServer")]
        [InlineData(@"CreateDataTable")]
        [InlineData(@"GetDatabaseOptions")]
        [InlineData(@"AutoGeneratedKey")]
        [InlineData(@"SelfGeneratedKey")]
        [InlineData(@"\bGenerateKey\b")]
        [InlineData(@"Register\(\)")]
        [InlineData(@"\.CreateConnection\(")]
        [InlineData(@"\bAttach\(")]
        [InlineData(@"(?<![A-Za-z])DatabaseTable<")]
        [InlineData(@"Insert<T\w*, ?T\w*>")]
        [InlineData(@"services\.AddDatabase\(")]
        [InlineData(@"\bCommandBuilderHelpers\b")]
        [InlineData(@"JsonSerializeOptions")]
        [InlineData(@"\bToJsonString\b")]
        [InlineData(@"\bTypes\.Type[A-Z]\w+")]
        [InlineData(@"\bDescriptorsHelpers\b")]
        [InlineData(@"\bGetTableMetaData\b")]
        [InlineData(@"\bGetTableProperties\b")]
        [InlineData(@"\bGetColumnName\b")]
        [InlineData(@"\bGetAll<")]
        public void No_page_but_the_guide_uses_a_removed_name(string removed)
        {
            var offenders = new List<string>();
            foreach (var file in PageFiles().Where(f => !IsGuide(f)))
            {
                var lines = Lines(file);
                for (var i = 0; i < lines.Length; i++)
                {
                    if (Regex.IsMatch(lines[i], removed) && !lines[i].Contains("<!-- changed in 7.0 -->", StringComparison.Ordinal))
                        offenders.Add($"{Relative(file)}:{i + 1}");
                }
            }

            Assert.Empty(offenders);
        }
    }
}

//<generated pages>
#pragma warning disable CS1998, CS0219, CS0168, IDE0059, IDE0051, CA1822, CA1812, CA1852, CS8321, CS0162, CA1861, CA2007, xUnit1051, CS0618
namespace cl2j.Database.Tests.DocumentationSamples.Pages.Readme
{
    using System.Data;
    using System.Data.Common;
    using System.Text.Json;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Options;
    using cl2j.Database.CommandBuilders;
    using cl2j.Database.Configuration;
    using cl2j.Database.DataAnnotations;
    using cl2j.Database.Databases;
    using cl2j.Database.Descriptors;
    using cl2j.Database.Exceptions;
    using cl2j.Database.Helpers;
    using cl2j.Database.Keys;
    using cl2j.Database.MySql;
    using cl2j.Database.PostgreSql;
    using cl2j.Database.SqlServer;
    using cl2j.Database.TypeHandlers;

    public static class Samples
    {
        public static async Task Readme5(IServiceCollection services, string connectionString)
        {
            //sample: Readme5
            services.AddSqlServerDatabase("orders", o => o.ConnectionString = connectionString);
            services.AddPostgreSqlDatabase("reporting", o =>
            {
                o.ConnectionString = connectionString;
                o.BulkInsertTimeout = TimeSpan.FromMinutes(10);
            });
            //end sample
        }

    }
}

namespace cl2j.Database.Tests.DocumentationSamples.Pages.Extending
{
    using System.Data;
    using System.Data.Common;
    using System.Text.Json;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Options;
    using cl2j.Database.CommandBuilders;
    using cl2j.Database.Configuration;
    using cl2j.Database.DataAnnotations;
    using cl2j.Database.Databases;
    using cl2j.Database.Descriptors;
    using cl2j.Database.Exceptions;
    using cl2j.Database.Helpers;
    using cl2j.Database.Keys;
    using cl2j.Database.MySql;
    using cl2j.Database.PostgreSql;
    using cl2j.Database.SqlServer;
    using cl2j.Database.TypeHandlers;

    //sample: Extending20
    public class JsonAsLongTextCommandBuilder : MySqlCommandBuilder
    {
        // A column type: what MariaDB makes of json, which has no JSON type of its own.
        protected override string GetJsonColumnType(ColumnAttribute attribute)
            => attribute.Length <= 0 ? "longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_bin" : base.GetJsonColumnType(attribute);
    }
    //end sample

    public static class Samples
    {
    }
}

namespace cl2j.Database.Tests.DocumentationSamples.Pages.GettingStarted
{
    using System.Data;
    using System.Data.Common;
    using System.Text.Json;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Options;
    using cl2j.Database.CommandBuilders;
    using cl2j.Database.Configuration;
    using cl2j.Database.DataAnnotations;
    using cl2j.Database.Databases;
    using cl2j.Database.Descriptors;
    using cl2j.Database.Exceptions;
    using cl2j.Database.Helpers;
    using cl2j.Database.Keys;
    using cl2j.Database.MySql;
    using cl2j.Database.PostgreSql;
    using cl2j.Database.SqlServer;
    using cl2j.Database.TypeHandlers;

    public static class Samples
    {
        public static async Task GettingStarted3(IServiceCollection services, string connectionString)
        {
            //sample: GettingStarted3
            services.AddSqlServerDatabase("orders", o => o.ConnectionString = connectionString);
            services.AddPostgreSqlDatabase("reporting", o => o.ConnectionString = connectionString);
            //end sample
        }

    }
}

namespace cl2j.Database.Tests.DocumentationSamples.Pages.ProvidersImplementingAProvider
{
    using System.Data;
    using System.Data.Common;
    using System.Text.Json;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Options;
    using cl2j.Database.CommandBuilders;
    using cl2j.Database.Configuration;
    using cl2j.Database.DataAnnotations;
    using cl2j.Database.Databases;
    using cl2j.Database.Descriptors;
    using cl2j.Database.Exceptions;
    using cl2j.Database.Helpers;
    using cl2j.Database.Keys;
    using cl2j.Database.MySql;
    using cl2j.Database.PostgreSql;
    using cl2j.Database.SqlServer;
    using cl2j.Database.TypeHandlers;

    //sample: ProvidersImplementingAProvider1
    public class DerivedMySqlCommandBuilder : MySqlCommandBuilder
    {
        public DerivedMySqlCommandBuilder()
        {
        }
    
        // A statement: name the storage engine, for a server whose default one has no transactions.
        public override TextStatement GetCreateTableStatement(TableDescriptor table)
        {
            var statement = base.GetCreateTableStatement(table);
            statement.Text += " ENGINE=InnoDB";
            return statement;
        }
    
        // A column type: what MariaDB makes of json, which has no JSON type of its own.
        protected override string GetJsonColumnType(ColumnAttribute attribute)
            => attribute.Length <= 0 ? "longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_bin" : base.GetJsonColumnType(attribute);
    
        // A key rule: the server numbers a short key too.
        protected override bool IsServerSuppliedType(Type storedType)
            => storedType == typeof(short) || base.IsServerSuppliedType(storedType);
    }
    //end sample

    //sample: ProvidersImplementingAProvider4
    // The command builder of the provider (derived from the MySQL one here, to be complete)
    public class FlagsCommandBuilder : MySqlCommandBuilder
    {
        protected override TypeMapper CreateTypeMapper(TypeMapper builtIn) => new NumericFlags(builtIn);
    }
    
    internal sealed class NumericFlags(TypeMapper inner) : DelegatingTypeMapper(inner)
    {
        private static readonly NumericFlagHandler Flag = new();
    
        // The built-in mapper first, so a handler registered for bool wins.
        public override TypeHandler? GetHandler(ColumnDescriptor column)
            => base.GetHandler(column)
                ?? ((Nullable.GetUnderlyingType(column.Property.PropertyType) ?? column.Property.PropertyType) == typeof(bool) ? Flag : null);
    }
    
    internal sealed class NumericFlagHandler : TypeHandler<bool, int>
    {
        public override int ToStored(bool value) => value ? 1 : 0;
    
        public override bool FromStored(int value) => value != 0;
    
        public override string? GetColumnType(ColumnDescriptor column) => "number(1)";
    }
    //end sample

    public static class Samples
    {
    }
}

namespace cl2j.Database.Tests.DocumentationSamples.Pages.ProvidersMysql
{
    using System.Data;
    using System.Data.Common;
    using System.Text.Json;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Options;
    using cl2j.Database.CommandBuilders;
    using cl2j.Database.Configuration;
    using cl2j.Database.DataAnnotations;
    using cl2j.Database.Databases;
    using cl2j.Database.Descriptors;
    using cl2j.Database.Exceptions;
    using cl2j.Database.Helpers;
    using cl2j.Database.Keys;
    using cl2j.Database.MySql;
    using cl2j.Database.PostgreSql;
    using cl2j.Database.SqlServer;
    using cl2j.Database.TypeHandlers;

    //sample: ProvidersMysql2
    [Table("BinaryKeyed")]
    public class BinaryKeyed
    {
        [Column(Name = "Id", TypeName = "binary(16)", IsKey = true, KeySource = KeySource.Caller)]
        public Guid Id { get; set; }
    }
    //end sample

    public static class Samples
    {
        public static async Task ProvidersMysql1(IServiceCollection services, string connectionString)
        {
            //sample: ProvidersMysql1
            services.AddMySqlDatabase(o => o.ConnectionString = connectionString);   // "Server=...;Database=app;User ID=...;Password=..."
            //end sample
        }

        public static async Task ProvidersMysql3(IServiceCollection services, string connectionString)
        {
            //sample: ProvidersMysql3
            services.AddMySqlDatabase((provider, o) => o.ConnectionString = provider.GetRequiredService<IConfiguration>().GetConnectionString("Orders"));
            //end sample
        }

    }
}

namespace cl2j.Database.Tests.DocumentationSamples.Pages.ProvidersPostgresql
{
    using System.Data;
    using System.Data.Common;
    using System.Text.Json;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Options;
    using cl2j.Database.CommandBuilders;
    using cl2j.Database.Configuration;
    using cl2j.Database.DataAnnotations;
    using cl2j.Database.Databases;
    using cl2j.Database.Descriptors;
    using cl2j.Database.Exceptions;
    using cl2j.Database.Helpers;
    using cl2j.Database.Keys;
    using cl2j.Database.MySql;
    using cl2j.Database.PostgreSql;
    using cl2j.Database.SqlServer;
    using cl2j.Database.TypeHandlers;

    public static class Samples
    {
        public static async Task ProvidersPostgresql1(IServiceCollection services, string connectionString)
        {
            //sample: ProvidersPostgresql1
            services.AddPostgreSqlDatabase(o => o.ConnectionString = connectionString);   // "Host=...;Database=...;Username=...;Password=..."
            //end sample
        }

        public static async Task ProvidersPostgresql3(IServiceCollection services, string connectionString)
        {
            //sample: ProvidersPostgresql3
            services.AddPostgreSqlDatabase((provider, o) => o.ConnectionString = provider.GetRequiredService<IConfiguration>().GetConnectionString("Orders"));
            //end sample
        }

    }
}

namespace cl2j.Database.Tests.DocumentationSamples.Pages.ReadmeMySql
{
    using System.Data;
    using System.Data.Common;
    using System.Text.Json;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Options;
    using cl2j.Database.CommandBuilders;
    using cl2j.Database.Configuration;
    using cl2j.Database.DataAnnotations;
    using cl2j.Database.Databases;
    using cl2j.Database.Descriptors;
    using cl2j.Database.Exceptions;
    using cl2j.Database.Helpers;
    using cl2j.Database.Keys;
    using cl2j.Database.MySql;
    using cl2j.Database.PostgreSql;
    using cl2j.Database.SqlServer;
    using cl2j.Database.TypeHandlers;

    public static class Samples
    {
        public static async Task ReadmeMySql1(IServiceCollection services)
        {
            //sample: ReadmeMySql1
            services.AddMySqlDatabase(o => o.ConnectionString = "Server=...;Database=app;User ID=...;Password=...");
            //end sample
        }

    }
}

namespace cl2j.Database.Tests.DocumentationSamples.Pages.ReadmePostgreSql
{
    using System.Data;
    using System.Data.Common;
    using System.Text.Json;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Options;
    using cl2j.Database.CommandBuilders;
    using cl2j.Database.Configuration;
    using cl2j.Database.DataAnnotations;
    using cl2j.Database.Databases;
    using cl2j.Database.Descriptors;
    using cl2j.Database.Exceptions;
    using cl2j.Database.Helpers;
    using cl2j.Database.Keys;
    using cl2j.Database.MySql;
    using cl2j.Database.PostgreSql;
    using cl2j.Database.SqlServer;
    using cl2j.Database.TypeHandlers;

    public static class Samples
    {
        public static async Task ReadmePostgreSql1(IServiceCollection services)
        {
            //sample: ReadmePostgreSql1
            services.AddPostgreSqlDatabase(o => o.ConnectionString = "Host=...;Database=app;Username=...;Password=...");
            //end sample
        }

    }
}

//</generated pages>
