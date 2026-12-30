using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;
using cl2j.Database.Exceptions;
using cl2j.Database.MySql;
using cl2j.Database.PostgreSql;
using cl2j.Database.SqlServer;
using cl2j.Database.TypeHandlers;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using Xunit;
//MySqlConnector has a class of this name too.
using MySqlCommandBuilder = cl2j.Database.MySql.MySqlCommandBuilder;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     A provider for a related engine derives one of the provider builders, overrides what
    ///     differs and registers it with <c>Add...Database&lt;TBuilder&gt;</c>. See issue #154.
    /// </summary>
    public class DerivedProviderTests
    {
        private const string ConnectionString = "Server=localhost;Database=Test";

        private static CancellationToken Token => TestContext.Current.CancellationToken;

        private sealed class DerivedSqlServer : SqlServerCommandBuilder;

        private sealed class ReplicaSqlServer : SqlServerCommandBuilder
        {
            protected override string QuoteIdentifier(string name) => "\"" + name + "\"";
        }

        private sealed class DerivedMySql : MySqlCommandBuilder;

        private sealed class DerivedPostgreSql : PostgreSqlCommandBuilder;

        /// <summary>Overrides the statement methods that take a table, and nothing else.</summary>
        private sealed class Marked : MySqlCommandBuilder
        {
            public override TextStatement GetTableExistsStatement(TableDescriptor table) => Mark(table, "TableExists");

            public override TextStatement GetDropTableStatement(TableDescriptor table) => Mark(table, "DropTable");

            public override TextStatement GetCreateTableStatement(TableDescriptor table) => Mark(table, "CreateTable");

            public override TextStatement GetInsertStatement(TableDescriptor table) => Mark(table, "Insert");

            public override TextStatement GetUpdateStatement(TableDescriptor table) => Mark(table, "Update");

            public override TextStatement GetUpdateColumnStatement(TableDescriptor table, string columnName) => Mark(table, "UpdateColumn " + columnName);

            public override TextStatement GetDeleteStatement(TableDescriptor table) => Mark(table, "Delete");

            public override TextStatement GetQueryStatement(TableDescriptor table) => Mark(table, "Query");

            public override TextStatement GetQueryStatement(TableDescriptor table, Type paramType) => Mark(table, "QueryBy " + paramType.Name);

            public override TextStatement GetQuerySingleStatement(TableDescriptor table, Type paramType) => Mark(table, "QuerySingleBy " + paramType.Name);

            public override TextStatement GetQueryByKeyStatement(TableDescriptor table) => Mark(table, "QueryByKey");

            public override TextStatement GetQueryByKeysStatement(TableDescriptor table, IEnumerable<object> values) => Mark(table, "QueryByKeys " + values.Count());

            private static TextStatement Mark(TableDescriptor table, string text) => new() { TableDescriptor = table, Text = text };
        }

        private static readonly Dictionary<string, Func<ICommandBuilder, TableDescriptor, TextStatement>> InterfaceMembers = new()
        {
            ["TableExists"] = (b, t) => b.GetTableExistsStatement(t),
            ["DropTable"] = (b, t) => b.GetDropTableStatement(t),
            ["CreateTable"] = (b, t) => b.GetCreateTableStatement(t),
            ["Insert"] = (b, t) => b.GetInsertStatement(t),
            ["Update"] = (b, t) => b.GetUpdateStatement(t),
            ["UpdateColumn Name"] = (b, t) => b.GetUpdateColumnStatement(t, "Name"),
            ["Delete"] = (b, t) => b.GetDeleteStatement(t),
            ["Query"] = (b, t) => b.GetQueryStatement(t),
            ["QueryBy Customer"] = (b, t) => b.GetQueryStatement(t, typeof(Customer)),
            ["QuerySingleBy Customer"] = (b, t) => b.GetQuerySingleStatement(t, typeof(Customer)),
            ["QueryByKey"] = (b, t) => b.GetQueryByKeyStatement(t),
            ["QueryByKeys 2"] = (b, t) => b.GetQueryByKeysStatement(t, ["a", "b"]),
        };

        public static TheoryData<string> Statements => [.. InterfaceMembers.Keys];

        [Theory]
        [MemberData(nameof(Statements))]
        public void The_interface_member_is_the_table_overload_a_derived_builder_overrides(string statement)
        {
            var builder = new Marked();

            Assert.Equal(statement, InterfaceMembers[statement](builder, TableDescriptorFactory.Create(typeof(Customer), builder)).Text);
        }

        [Theory]
        [InlineData(typeof(SqlServerCommandBuilder))]
        [InlineData(typeof(MySqlCommandBuilder))]
        [InlineData(typeof(PostgreSqlCommandBuilder))]
        public void No_provider_overrides_a_statement_method_that_takes_a_table(Type builder)
        {
            var statements = typeof(RelationalCommandBuilder).GetMethods()
                .Where(m => m.ReturnType == typeof(TextStatement) && m.GetParameters()[0].ParameterType == typeof(TableDescriptor))
                .ToList();

            Assert.Equal(InterfaceMembers.Count, statements.Count);
            Assert.All(statements, statement => Assert.Equal(
                WrittenByTheProvider(builder, statement.Name) ? builder : typeof(RelationalCommandBuilder),
                builder.GetMethod(statement.Name, [.. statement.GetParameters().Select(p => p.ParameterType)])!.DeclaringType));
        }

        //The statements a provider writes itself. A single row is asked of SQL Server and PostgreSQL
        //starting from the text of the table overload of GetQueryStatement, which is left to a derived
        //builder. SQL Server also rounds the number of keys before the base writes the IN list.
        private static bool WrittenByTheProvider(Type builder, string statement) => statement switch
        {
            nameof(RelationalCommandBuilder.GetQuerySingleStatement) => builder != typeof(MySqlCommandBuilder),
            nameof(RelationalCommandBuilder.GetQueryByKeysStatement) => builder == typeof(SqlServerCommandBuilder),
            _ => false
        };

        public static TheoryData<string> Providers => ["SqlServer", "MySql", "PostgreSql"];

        private static void Configure(DatabaseOptions options) => options.ConnectionString = ConnectionString;

        //The derived builder of a provider, the default database or a named one.
        private static IDatabaseBuilder AddDerived(IServiceCollection services, string provider, string? name, Action<IServiceProvider>? asked = null)
        {
            T Make<T>(IServiceProvider serviceProvider) where T : new()
            {
                asked?.Invoke(serviceProvider);
                return new T();
            }

            return provider switch
            {
                "SqlServer" => name is null
                    ? services.AddSqlServerDatabase(Configure, Make<DerivedSqlServer>)
                    : services.AddSqlServerDatabase(name, Configure, Make<DerivedSqlServer>),
                "MySql" => name is null
                    ? services.AddMySqlDatabase(Configure, Make<DerivedMySql>)
                    : services.AddMySqlDatabase(name, Configure, Make<DerivedMySql>),
                _ => name is null
                    ? services.AddPostgreSqlDatabase(Configure, Make<DerivedPostgreSql>)
                    : services.AddPostgreSqlDatabase(name, Configure, Make<DerivedPostgreSql>),
            };
        }

        private static (Type Builder, Type Database) Expected(string provider) => provider switch
        {
            "SqlServer" => (typeof(DerivedSqlServer), typeof(SqlServerDatabase)),
            "MySql" => (typeof(DerivedMySql), typeof(MySqlDatabase)),
            _ => (typeof(DerivedPostgreSql), typeof(PostgreSqlDatabase)),
        };

        private sealed class Settings;

        [Theory]
        [MemberData(nameof(Providers))]
        public void The_default_database_gets_the_builder_the_factory_returns(string provider)
        {
            var settings = new Settings();
            var services = new ServiceCollection().AddSingleton(settings);
            var given = new List<Settings>();
            AddDerived(services, provider, null, serviceProvider => given.Add(serviceProvider.GetRequiredService<Settings>()));

            using var root = services.BuildServiceProvider();
            var database = root.GetRequiredService<IDatabase>();
            var builder = root.GetRequiredService<ICommandBuilder>();

            Assert.IsType(Expected(provider).Builder, builder);
            Assert.IsType(Expected(provider).Database, database);
            Assert.Same(builder, root.GetRequiredService<ICommandBuilder>());
            //Asked once, and given the service provider of the database.
            Assert.Same(settings, Assert.Single(given));
        }

        [Theory]
        [MemberData(nameof(Providers))]
        public void A_named_database_gets_the_builder_the_factory_returns(string provider)
        {
            var settings = new Settings();
            var services = new ServiceCollection().AddSingleton(settings);
            var given = new List<Settings>();
            var registered = AddDerived(services, provider, "other", serviceProvider => given.Add(serviceProvider.GetRequiredService<Settings>()));

            using var root = services.BuildServiceProvider();
            var database = root.GetRequiredKeyedService<IDatabase>("other");

            Assert.Equal("other", registered.Name);
            Assert.IsType(Expected(provider).Builder, root.GetRequiredKeyedService<ICommandBuilder>("other"));
            Assert.IsType(Expected(provider).Database, database);
            Assert.Null(root.GetService<ICommandBuilder>());
            Assert.Same(settings, Assert.Single(given));
        }

        [Fact]
        public void Two_named_databases_each_have_their_own_builder_type()
        {
            var services = new ServiceCollection();
            services.AddSqlServerDatabase<DerivedSqlServer>("primary", Configure, _ => new DerivedSqlServer());
            services.AddSqlServerDatabase<ReplicaSqlServer>("replica", Configure, _ => new ReplicaSqlServer());

            using var root = services.BuildServiceProvider();
            var primary = root.GetRequiredKeyedService<ICommandBuilder>("primary");
            var replica = root.GetRequiredKeyedService<ICommandBuilder>("replica");

            Assert.IsType<DerivedSqlServer>(primary);
            Assert.IsType<ReplicaSqlServer>(replica);
            Assert.Contains("[Customer]", primary.QueryStatement(typeof(Customer)).Text, StringComparison.Ordinal);
            Assert.Contains("\"Customer\"", replica.QueryStatement(typeof(Customer)).Text, StringComparison.Ordinal);
        }

        private sealed class Shipment
        {
            public int Id { get; set; }

            public bool Fragile { get; set; }

            public int Weight { get; set; }

            [Column(Length = 20)]
            public string Label { get; set; } = string.Empty;
        }

        private sealed class WeightMapper(TypeMapper inner) : DelegatingTypeMapper(inner)
        {
            public override string? GetColumnType(ColumnDescriptor column)
                => column.Name == "Weight" ? "weight_type" : base.GetColumnType(column);
        }

        [Theory]
        [MemberData(nameof(Providers))]
        public void What_is_registered_on_the_database_reaches_a_derived_builder(string provider)
        {
            var services = new ServiceCollection();
            AddDerived(services, provider, null)
                .MapTable<Shipment>("Shipments_eu")
                .AddTypeHandler<bool, string>(value => value ? "yes" : "no", stored => stored == "yes")
                .UseTypeMapper(mapper => new WeightMapper(mapper))
                .Entity<Shipment>(e => e.Column(s => s.Label).Name("Caption"));

            using var root = services.BuildServiceProvider();
            var builder = Assert.IsAssignableFrom<RelationalCommandBuilder>(root.GetRequiredService<ICommandBuilder>());
            var statement = builder.CreateTableStatement(typeof(Shipment));

            Assert.Equal("Shipments_eu", statement.TableDescriptor.Name);
            Assert.NotNull(builder.TypeHandlers);
            Assert.Equal(typeof(string), statement.TableDescriptor.Columns.Single(c => c.Name == "Fragile").StoredType);
            Assert.Contains("weight_type", statement.Text, StringComparison.Ordinal);
            Assert.Contains("Caption", statement.Text, StringComparison.Ordinal);
        }

        [Theory]
        [MemberData(nameof(Providers))]
        public void The_arguments_of_a_typed_registration_are_checked(string provider)
        {
            var services = new ServiceCollection();

            Assert.Equal("builder", Assert.Throws<ArgumentNullException>(() => Register(services, null, false)).ParamName);
            Assert.Equal("builder", Assert.Throws<ArgumentNullException>(() => Register(services, "other", false)).ParamName);
            Assert.Equal("name", Assert.Throws<ArgumentException>(() => Register(services, " ", true)).ParamName);
            Assert.Equal("name", Assert.Throws<ArgumentNullException>(() => Register(services, null!, true, named: true)).ParamName);

            IDatabaseBuilder Register(IServiceCollection collection, string? name, bool withFactory, bool? named = null)
            {
                Func<IServiceProvider, DerivedSqlServer> sqlServer = withFactory ? _ => new DerivedSqlServer() : null!;
                Func<IServiceProvider, DerivedMySql> mySql = withFactory ? _ => new DerivedMySql() : null!;
                Func<IServiceProvider, DerivedPostgreSql> postgreSql = withFactory ? _ => new DerivedPostgreSql() : null!;
                var byName = named ?? name is not null;

                return provider switch
                {
                    "SqlServer" => byName ? collection.AddSqlServerDatabase(name!, Configure, sqlServer) : collection.AddSqlServerDatabase(Configure, sqlServer),
                    "MySql" => byName ? collection.AddMySqlDatabase(name!, Configure, mySql) : collection.AddMySqlDatabase(Configure, mySql),
                    _ => byName ? collection.AddPostgreSqlDatabase(name!, Configure, postgreSql) : collection.AddPostgreSqlDatabase(Configure, postgreSql),
                };
            }
        }

        [Theory]
        [InlineData(null, "the default database")]
        [InlineData("other", "the database 'other'")]
        public void A_factory_that_returns_no_builder_is_refused(string? name, string database)
        {
            var services = new ServiceCollection();
            services.AddDatabaseProvider(name, Configure, serviceProvider => null!, (options, builder, logger) => new RecordingDatabase(builder, options, logger));

            using var root = services.BuildServiceProvider();
            var failure = Assert.Throws<DatabaseException>(() => name is null
                ? root.GetRequiredService<ICommandBuilder>()
                : root.GetRequiredKeyedService<ICommandBuilder>(name));

            Assert.Equal($"The command builder factory of {database} returned null.", failure.Message);
        }

        [Fact]
        public void A_provider_of_your_own_is_registered_with_a_factory_that_is_given_the_service_provider()
        {
            var settings = new Settings();
            var services = new ServiceCollection().AddSingleton(settings);
            Settings? given = null;
            var made = new TestProviderCommandBuilder();
            services.AddDatabaseProvider(
                null,
                Configure,
                serviceProvider =>
                {
                    given = serviceProvider.GetRequiredService<Settings>();
                    return made;
                },
                (options, builder, logger) => new RecordingDatabase(builder, options, logger));

            using var root = services.BuildServiceProvider();

            Assert.Same(made, root.GetRequiredService<ICommandBuilder>());
            Assert.Same(settings, given);
            Assert.Equal("commandBuilderFactory", Assert.Throws<ArgumentNullException>(
                () => services.AddDatabaseProvider("x", Configure, (Func<IServiceProvider, ICommandBuilder>)null!, (_, _, _) => null!)).ParamName);
        }

        /// <summary>A related engine whose server numbers a nullable key.</summary>
        private sealed class NullableKeys : SqlServerCommandBuilder
        {
            protected override bool IsServerSuppliedType(Type storedType)
                => storedType == typeof(int?) || storedType == typeof(long?) || base.IsServerSuppliedType(storedType);
        }

        private sealed class NullableBig
        {
            [Column(IsKey = true)]
            public long? Id { get; set; }

            public int Position { get; set; }
        }

        private sealed class NullableSmall
        {
            [Column(IsKey = true)]
            public int? Id { get; set; }

            public int Position { get; set; }
        }

        [Theory]
        [InlineData(typeof(NullableBig), "bigint")]
        [InlineData(typeof(NullableSmall), "int")]
        public void A_nullable_identity_is_read_back_as_the_type_it_wraps(Type entity, string cast)
        {
            var statement = new NullableKeys().InsertStatement(entity);

            Assert.EndsWith($";SELECT CAST(SCOPE_IDENTITY() AS {cast})", statement.Text, StringComparison.Ordinal);
        }

        private sealed class RowsPerStatement(int rows) : MySqlCommandBuilder
        {
            protected override int InsertBatchRows => rows;
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        public async Task A_bulk_insert_is_refused_when_a_statement_would_take_less_than_one_row(int rows)
        {
            //No server is reached: the connection is closed, and the transaction is not its own, so
            //that none is begun.
            await using var connection = new MySqlConnection();
            await using var transaction = new RecordingTransaction(connection);

            var failure = await Assert.ThrowsAsync<DatabaseException>(
                () => new RowsPerStatement(rows).BulkInsert(connection, [new Customer { Id = "a", Name = "A" }], new DatabaseOptions(), Token, transaction));

            Assert.Equal($"'RowsPerStatement.InsertBatchRows' must be at least 1: it is {rows}.", failure.Message);
        }
    }
}
