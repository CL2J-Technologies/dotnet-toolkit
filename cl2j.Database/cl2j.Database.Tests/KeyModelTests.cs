using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;
using cl2j.Database.Domain;
using cl2j.Database.Exceptions;
using cl2j.Database.Helpers;
using cl2j.Database.Keys;
using cl2j.Database.SqlServer;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     The key model: whether a column is a key is apart from who supplies its value, the server,
    ///     a key generator or the caller. Every 6.7 declaration (<see cref="KeyType"/>,
    ///     <c>KeyPrefix</c>, the <c>IIdentifierGenerator</c>) is translated into that model in one
    ///     place, <see cref="TableDescriptorFactory"/>, and every statement reads the model.
    /// </summary>
    public class KeyModelTests
    {
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        private static ICommandBuilder SqlServerBuilder()
        {
            TestProviders.RegisterSqlServer();
            return CommandBuilderFactory.GetCommandBuilder(new SqlConnection());
        }

        private static TableDescriptor Describe(Type type) => TableDescriptorFactory.Create(type, SqlServerBuilder().DatabaseFormatter);

        private static ColumnDescriptor Column(Type type, string name) => Describe(type).Columns.Single(c => c.Name == name);

        private static string Normalise(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

        //A SQL Server command builder made through dependency injection, with the handler of
        //CustomerId. The container stays alive: it is the database's service provider.
        private static (ServiceProvider Provider, ICommandBuilder Builder) Container(Action<IServiceCollection>? register = null, IIdentifierGenerator? identifierGenerator = null)
        {
            var services = new ServiceCollection();
            services.AddSqlServerDatabase(o => o.ConnectionString = "Server=localhost;Database=Test", identifierGenerator)
                .AddTypeHandler(new CustomerIdHandler());
            register?.Invoke(services);
            var provider = services.BuildServiceProvider();
            return (provider, provider.GetRequiredService<ICommandBuilder>());
        }

        private static RecordingDbConnection Connect(ICommandBuilder builder)
        {
            var connection = new RecordingDbConnection { ParameterFactory = () => new SqlParameter() };
            DatabaseConnectionContext.Attach(connection, new DatabaseContext(builder, new DatabaseOptions(), NullLogger.Instance));
            return connection;
        }

        private static object? Bound(RecordingDbCommand command, string name)
            => command.Parameters.Cast<System.Data.Common.DbParameter>().Single(p => p.ParameterName == name).Value;

        #region Resolution, one test per declaration

        [Fact]
        public void A_column_that_declares_no_key_is_not_a_key()
        {
            var column = Column(typeof(NotAKeyRow), "Number");

            Assert.False(column.IsKey);
            Assert.Null(column.KeySource);
            Assert.Null(column.KeyGenerator);
        }

        [Theory]
        [InlineData(typeof(PlainIntKeyRow), KeySource.Server)]
        [InlineData(typeof(PlainLongKeyRow), KeySource.Server)]
        [InlineData(typeof(PlainGuidKeyRow), KeySource.Server)]
        [InlineData(typeof(PlainStringKeyRow), KeySource.Caller)]
        [InlineData(typeof(ConventionIdRow), KeySource.Server)]
        [InlineData(typeof(ExplicitDefaultRow), KeySource.Server)]
        public void A_plain_key_is_supplied_by_the_server_when_it_is_a_single_int_long_or_guid(Type type, KeySource expected)
        {
            var column = Column(type, "Id");

            Assert.True(column.IsKey);
            Assert.Equal(expected, column.KeySource);
            Assert.Null(column.KeyGenerator);
        }

        [Theory]
        [InlineData("OrderId")]
        [InlineData("LineNo")]
        public void Every_part_of_a_composite_plain_key_is_supplied_by_the_caller(string name)
        {
            var column = Column(typeof(PlainCompositeRow), name);

            Assert.Equal(KeySource.Caller, column.KeySource);
            Assert.Null(column.KeyGenerator);
        }

        [Fact]
        public void An_auto_generated_key_comes_from_the_identifier_generator_of_the_database()
        {
            var (provider, builder) = Container(identifierGenerator: new FixedIdentifierGenerator("fixed"));
            using (provider)
            {
                var column = TableDescriptorFactory.Create(typeof(AutoRow), builder.DatabaseFormatter).Keys.Single();

                Assert.Equal(KeySource.Generator, column.KeySource);
                Assert.Equal(typeof(string), column.KeyGenerator!.KeyType);
                Assert.Equal("fixed", column.KeyGenerator.NewKey(column));
            }
        }

        [Fact]
        public void A_self_generated_key_is_supplied_by_the_caller_with_the_generator_of_NewKey()
        {
            var column = Column(typeof(SelfRow), "Id");

            Assert.Equal(KeySource.Caller, column.KeySource);
            var key = Assert.IsType<string>(column.KeyGenerator!.NewKey(column));
            Assert.StartsWith("se_", key, StringComparison.Ordinal);
            Assert.Equal(3 + 32, key.Length);
        }

        [Fact]
        public void The_identifier_generator_of_a_formatter_that_is_not_a_command_builder_is_the_default_one()
        {
            var column = TableDescriptorFactory.Create(typeof(AutoRow), new PlainFormatter()).Keys.Single();

            var key = Assert.IsType<string>(column.KeyGenerator!.NewKey(column));
            Assert.StartsWith("au_", key, StringComparison.Ordinal);
            Assert.Equal(3 + 32, key.Length);
        }

        [Theory]
        [InlineData(typeof(ServerIntRow))]
        [InlineData(typeof(ServerLongRow))]
        [InlineData(typeof(ServerGuidRow))]
        public void A_server_key_is_a_single_int_long_or_guid(Type type)
        {
            var column = Column(type, "Id");

            Assert.Equal(KeySource.Server, column.KeySource);
            Assert.Null(column.KeyGenerator);
        }

        [Theory]
        [InlineData(typeof(ServerStringRow), "ServerStringRow.Id")]
        [InlineData(typeof(ServerCompositeRow), "ServerCompositeRow.Id")]
        [InlineData(typeof(ServerWithGeneratorRow), "ServerWithGeneratorRow.Id")]
        public void A_server_key_of_another_kind_is_refused_and_named(Type type, string name)
        {
            var exception = Assert.Throws<DatabaseException>(() => Describe(type));

            Assert.Contains(name, exception.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void A_caller_key_has_no_generator_unless_it_names_one()
        {
            var plain = Column(typeof(CallerIntRow), "Id");
            var generated = Column(typeof(CallerWithGeneratorRow), "Id");

            Assert.Equal(KeySource.Caller, plain.KeySource);
            Assert.Null(plain.KeyGenerator);
            Assert.Equal(KeySource.Caller, generated.KeySource);
            Assert.IsType<GuidV7KeyGenerator>(generated.KeyGenerator);
        }

        [Theory]
        [InlineData(typeof(GeneratedGuidRow), typeof(GuidV7KeyGenerator))]
        [InlineData(typeof(GeneratedExplicitRow), typeof(CountingLongGenerator))]
        public void A_key_that_names_a_generator_is_generated_by_it(Type type, Type generator)
        {
            var column = Column(type, "Id");

            Assert.True(column.IsKey);
            Assert.Equal(KeySource.Generator, column.KeySource);
            Assert.IsType(generator, column.KeyGenerator);
        }

        [Fact]
        public void A_generator_registered_in_the_service_provider_of_the_database_is_taken_from_it()
        {
            var registered = new PrefixOnlyGenerator("di_");
            var counting = new CountingLongGenerator();
            var (provider, builder) = Container(services => services.AddSingleton(registered).AddSingleton(counting));
            using (provider)
            {
                Assert.Same(registered, TableDescriptorFactory.Create(typeof(NoConstructorRow), builder.DatabaseFormatter).Keys.Single().KeyGenerator);
                Assert.Same(counting, TableDescriptorFactory.Create(typeof(GeneratedExplicitRow), builder.DatabaseFormatter).Keys.Single().KeyGenerator);
            }
        }

        [Fact]
        public void A_generator_the_service_provider_does_not_have_is_made_with_its_parameterless_constructor()
        {
            var (provider, builder) = Container();
            using (provider)
            {
                Assert.IsType<CountingLongGenerator>(TableDescriptorFactory.Create(typeof(GeneratedExplicitRow), builder.DatabaseFormatter).Keys.Single().KeyGenerator);
            }
        }

        [Theory]
        [InlineData(typeof(NoConstructorRow), "NoConstructorRow.Id", "PrefixOnlyGenerator")]
        [InlineData(typeof(NotAGeneratorRow), "NotAGeneratorRow.Id", "String")]
        [InlineData(typeof(MismatchedGeneratorRow), "MismatchedGeneratorRow.Id", "GuidV7KeyGenerator")]
        [InlineData(typeof(GeneratorWithoutTypeRow), "GeneratorWithoutTypeRow.Id", "KeyGenerator")]
        public void A_generator_that_cannot_serve_the_key_is_refused_and_named(Type type, string name, string reason)
        {
            var exception = Assert.Throws<DatabaseException>(() => Describe(type));

            Assert.Contains(name, exception.Message, StringComparison.Ordinal);
            Assert.Contains(reason, exception.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void A_generator_may_make_the_type_a_type_handler_stores_the_key_as()
        {
            var (provider, builder) = Container();
            using (provider)
            {
                var column = TableDescriptorFactory.Create(typeof(TypedIdGeneratedRow), builder.DatabaseFormatter).Keys.Single();

                Assert.Equal(KeySource.Generator, column.KeySource);
                Assert.IsType<GuidV7KeyGenerator>(column.KeyGenerator);
            }

            //Without the handler, a Guid is not a CustomerId.
            Assert.Throws<DatabaseException>(() => Describe(typeof(TypedIdGeneratedRow)));
        }

        [Fact]
        public void A_generator_may_make_the_type_of_the_property_itself()
        {
            Assert.IsType<CustomerIdGenerator>(Column(typeof(TypedIdOwnGeneratorRow), "Id").KeyGenerator);
        }

        [Theory]
        [InlineData(typeof(MixedAutoRow))]
        [InlineData(typeof(MixedSelfRow))]
        public void A_column_that_mixes_the_67_and_70_key_declarations_is_refused(Type type)
        {
            var exception = Assert.Throws<DatabaseException>(() => Describe(type));

            Assert.Contains("mixes the 6.7 and 7.0 key declarations", exception.Message, StringComparison.Ordinal);
            Assert.Contains($"{type.Name}.Id", exception.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void A_key_source_that_is_not_defined_is_refused()
        {
            var exception = Assert.Throws<DatabaseException>(() => Describe(typeof(UndefinedSourceRow)));

            Assert.Contains("UndefinedSourceRow.Id", exception.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void Each_part_of_a_composite_key_resolves_on_its_own()
        {
            var descriptor = Describe(typeof(MixedCompositeRow));

            Assert.Equal(KeySource.Generator, descriptor.Columns.Single(c => c.Name == "Batch").KeySource);
            Assert.Equal(KeySource.Caller, descriptor.Columns.Single(c => c.Name == "Code").KeySource);
            Assert.Null(descriptor.Columns.Single(c => c.Name == "Label").KeySource);
        }

        [Fact]
        public void A_key_source_or_a_generator_alone_makes_a_key_and_turns_off_the_Id_convention()
        {
            var descriptor = Describe(typeof(SourceOnlyRow));

            Assert.Equal(["Code"], descriptor.Keys.Select(k => k.Name));
            Assert.Null(descriptor.Columns.Single(c => c.Name == "Id").KeySource);
        }

        #endregion

        #region Statements

        [Theory]
        [InlineData(typeof(ServerIntRow), "INSERT INTO [KmServerInt] ([Label]) VALUES (@Label);SELECT CAST(SCOPE_IDENTITY() AS int)")]
        [InlineData(typeof(ServerLongRow), "INSERT INTO [KmServerLong] ([Label]) VALUES (@Label);SELECT CAST(SCOPE_IDENTITY() AS bigint)")]
        [InlineData(typeof(ServerGuidRow), "INSERT INTO [KmServerGuid] ([Label]) VALUES (@Label)")]
        [InlineData(typeof(CallerIntRow), "INSERT INTO [KmCallerInt] ([Id],[Label]) VALUES (@Id,@Label)")]
        [InlineData(typeof(SelfIntRow), "INSERT INTO [KmSelfInt] ([Id],[Label]) VALUES (@Id,@Label)")]
        [InlineData(typeof(GeneratedGuidRow), "INSERT INTO [KmGeneratedGuid] ([Id],[Label]) VALUES (@Id,@Label)")]
        public void Insert_leaves_out_server_keys_only(Type type, string expected)
        {
            Assert.Equal(expected, SqlServerBuilder().GetInsertStatement(type).Text);
        }

        [Theory]
        [InlineData(typeof(ServerIntRow), "[Id] int IDENTITY(1,1) PRIMARY KEY", false)]
        [InlineData(typeof(ServerLongRow), "[Id] bigint IDENTITY(1,1) PRIMARY KEY", false)]
        [InlineData(typeof(ServerGuidRow), "[Id] uniqueidentifier DEFAULT NEWID() PRIMARY KEY", false)]
        [InlineData(typeof(CallerIntRow), "[Id] int NOT NULL", true)]
        [InlineData(typeof(SelfIntRow), "[Id] int NOT NULL", true)]
        [InlineData(typeof(GeneratedGuidRow), "[Id] uniqueidentifier NOT NULL", true)]
        [InlineData(typeof(GeneratedExplicitRow), "[Id] bigint NOT NULL", true)]
        public void Create_table_declares_a_key_by_its_source_and_type(Type type, string key, bool constraint)
        {
            var builder = SqlServerBuilder();
            var table = Describe(type).Name;

            var text = Normalise(builder.GetCreateTableStatement(type).Text);

            Assert.Contains($"\t{key}\n", text, StringComparison.Ordinal);
            Assert.Equal(constraint, text.Contains($"CONSTRAINT [PK_{table}] PRIMARY KEY ([Id])", StringComparison.Ordinal));
        }

        [Fact]
        public void A_single_int_key_supplied_by_the_caller_is_created_without_identity()
        {
            var text = Normalise(SqlServerBuilder().GetCreateTableStatement(typeof(SelfIntRow)).Text);

            var expected =
                "CREATE TABLE [KmSelfInt] \n" +
                "(\n" +
                "\t[Id] int NOT NULL\n" +
                "\t,CONSTRAINT [PK_KmSelfInt] PRIMARY KEY ([Id])\n" +
                "\t,[Label] varchar(20)\n" +
                ")\n";
            Assert.Equal(expected, text);
        }

        [Fact]
        public void A_key_of_a_type_no_provider_declares_is_still_refused()
        {
            var exception = Assert.Throws<DatabaseException>(() => SqlServerBuilder().GetCreateTableStatement(typeof(CallerDoubleRow)));

            Assert.Equal("Unsupported key type 'Double'", exception.Message);
        }

        #endregion

        #region Insert and BulkInsert

        [Fact]
        public async Task Insert_replaces_a_generator_key_with_a_new_one()
        {
            var connection = Connect(SqlServerBuilder());
            var preset = Guid.NewGuid();
            var row = new GeneratedGuidRow { Id = preset, Label = "a" };

            await connection.Insert(row, Token);

            Assert.NotEqual(preset, row.Id);
            Assert.Equal(7, row.Id.Version);
            Assert.Equal(row.Id, Bound(connection.Commands.Single(), "Id"));
        }

        [Fact]
        public async Task Insert_sends_a_caller_key_as_set_even_when_it_has_a_generator()
        {
            var connection = Connect(SqlServerBuilder());
            var preset = Guid.NewGuid();
            var row = new CallerWithGeneratorRow { Id = preset };

            await connection.Insert(row, Token);

            Assert.Equal(preset, row.Id);
            Assert.Equal(preset, Bound(connection.Commands.Single(), "Id"));
        }

        [Fact]
        public async Task Insert_converts_a_stored_value_from_the_generator_through_the_type_handler()
        {
            var (provider, builder) = Container();
            using (provider)
            {
                var connection = Connect(builder);
                var row = new TypedIdGeneratedRow();

                await connection.Insert(row, Token);

                Assert.Equal(7, row.Id.Value.Version);
                Assert.Equal(row.Id.Value, Bound(connection.Commands.Single(), "Id"));
            }
        }

        [Fact]
        public async Task Insert_sets_a_value_of_the_property_type_as_it_is()
        {
            var connection = Connect(SqlServerBuilder());
            var row = new TypedIdOwnGeneratorRow();

            await connection.Insert(row, Token);

            Assert.Equal(CustomerIdGenerator.Value, row.Id);
        }

        [Fact]
        public async Task BulkInsert_generates_one_key_per_row_and_leaves_out_server_keys()
        {
            var builder = new TestProviderCommandBuilder();
            var connection = Connect(builder);
            GeneratedGuidRow[] rows = [new() { Label = "a" }, new() { Label = "b" }, new() { Label = "c" }];

            await connection.BulkInsert(rows, Token);

            Assert.Equal(3, rows.Select(r => r.Id).Distinct().Count());
            Assert.All(rows, r => Assert.Equal(7, r.Id.Version));
            Assert.Equal(rows.Select(r => (object)r.Id), builder.LastBulk!.Rows.Rows.Cast<System.Data.DataRow>().Select(r => r["Id"]));

            await connection.BulkInsert([new ServerIntRow { Label = "x" }], Token);
            Assert.Equal(["Label"], builder.LastBulk!.Columns.Select(c => c.Name));
        }

        [Fact]
        public async Task BulkInsert_sends_a_caller_key_as_set()
        {
            var builder = new TestProviderCommandBuilder();
            var connection = Connect(builder);
            var preset = Guid.NewGuid();

            await connection.BulkInsert([new CallerWithGeneratorRow { Id = preset }], Token);

            Assert.Equal(preset, builder.LastBulk!.Rows.Rows[0]["Id"]);
        }

        #endregion

        #region NewKey

        [Fact]
        public async Task NewKey_of_TKey_returns_a_value_from_the_only_key_generator()
        {
            var connection = Connect(SqlServerBuilder());

            var generated = await connection.Table<GeneratedGuidRow>().NewKey<Guid>(Token);
            var caller = await connection.Table<CallerWithGeneratorRow>().NewKey<Guid>(Token);

            Assert.Equal(7, generated.Version);
            Assert.Equal(7, caller.Version);
        }

        [Fact]
        public async Task NewKey_of_TKey_refuses_a_type_with_no_key_generator()
        {
            var connection = Connect(SqlServerBuilder());

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => connection.Table<PlainStringKeyRow>().NewKey<string>(Token));

            Assert.Contains("PlainStringKeyRow", exception.Message, StringComparison.Ordinal);
            Assert.Contains("no key generator", exception.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task NewKey_of_TKey_refuses_a_type_with_two_key_generators()
        {
            var connection = Connect(SqlServerBuilder());

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => connection.Table<TwoGeneratorsRow>().NewKey<Guid>(Token));

            Assert.Contains("Batch", exception.Message, StringComparison.Ordinal);
            Assert.Contains("Id", exception.Message, StringComparison.Ordinal);
            Assert.Contains("2 keys", exception.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task NewKey_of_TKey_refuses_a_type_the_key_is_not()
        {
            var connection = Connect(SqlServerBuilder());

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => connection.Table<GeneratedGuidRow>().NewKey<long>(Token));

            Assert.Contains("Guid", exception.Message, StringComparison.Ordinal);
            Assert.Contains("Int64", exception.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task NewKey_of_TKey_gives_a_typed_id_or_the_value_it_is_stored_as()
        {
            var (provider, builder) = Container();
            using (provider)
            {
                var connection = Connect(builder);

                var typed = await connection.Table<TypedIdGeneratedRow>().NewKey<CustomerId>(Token);
                var stored = await connection.Table<TypedIdGeneratedRow>().NewKey<Guid>(Token);

                Assert.Equal(7, typed.Value.Version);
                Assert.Equal(7, stored.Version);
            }
        }

        [Fact]
        public async Task NewKey_of_a_string_still_serves_a_67_generated_key()
        {
            var connection = Connect(SqlServerBuilder());

            Assert.StartsWith("au_", await connection.Table<AutoRow>().NewKey(Token), StringComparison.Ordinal);
            Assert.StartsWith("se_", await connection.NewKey<SelfRow>(), StringComparison.Ordinal);
        }

        [Fact]
        public async Task NewKey_of_a_string_names_NewKey_of_TKey_for_a_key_of_another_type()
        {
            var connection = Connect(SqlServerBuilder());

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => connection.Table<GeneratedGuidRow>().NewKey(Token));

            Assert.Contains("NewKey<TKey>", exception.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task NewKey_of_a_string_still_refuses_a_type_with_nothing_to_generate()
        {
            var connection = Connect(SqlServerBuilder());

            await Assert.ThrowsAsync<DatabaseException>(() => connection.NewKey<PlainIntKeyRow>());
        }

        #endregion

        #region Keys types

        [Fact]
        public void A_Guid_v7_generator_makes_version_7_guids()
        {
            IKeyGenerator generator = new GuidV7KeyGenerator();

            Assert.Equal(typeof(Guid), generator.KeyType);
            Assert.Equal(7, Assert.IsType<Guid>(generator.NewKey(Column(typeof(GeneratedGuidRow), "Id"))).Version);
        }

        [Fact]
        public void A_prefixed_string_generator_makes_keys_as_long_as_the_identifier_generator_does()
        {
            var column = Column(typeof(AutoRow), "Id");
            IKeyGenerator generator = new PrefixedStringKeyGenerator("ord_");

            var key = Assert.IsType<string>(generator.NewKey(column));

            Assert.Equal(typeof(string), generator.KeyType);
            Assert.StartsWith("ord_", key, StringComparison.Ordinal);
            Assert.Equal(GuidIdentifierGenerator.Default.GenerateKey(Column(typeof(PlainStringKeyRow), "Id")).Length, key.Length - "ord_".Length);
        }

        #endregion

        #region Reader

        [Theory]
        [InlineData(typeof(CallerIntRow), "S")]
        [InlineData(typeof(ServerIntRow), "S")]
        [InlineData(typeof(PlainIntKeyRow), "S")]
        [InlineData(typeof(ConventionIdRow), "S")]
        [InlineData(typeof(CallerWithGeneratorRow), "O")]
        [InlineData(typeof(GeneratedGuidRow), "O")]
        [InlineData(typeof(AutoRow), "O")]
        [InlineData(typeof(SelfRow), "O")]
        public void A_key_is_read_strictly_unless_it_has_a_generator(Type type, string mode)
        {
            Assert.Contains($"|Id=Id:{mode}", RuntimeRowReader.Shape(Describe(type)), StringComparison.Ordinal);
        }

        #endregion

        #region Entities and generators

        private sealed class PlainFormatter : IDatabaseFormatter
        {
            public string FormatTableName(string table, string? schema = null) => table;
            public string FormatColumnName(string name) => name;
            public string GetColumnDataType(ColumnDescriptor column) => throw new NotSupportedException();
            public string GetColumnKeyType(ColumnDescriptor column) => throw new NotSupportedException();
            public string FormatParameterName(string name) => "@" + name;
        }

        private sealed class FixedIdentifierGenerator(string key) : IIdentifierGenerator
        {
            public string GenerateKey(ColumnDescriptor columnDescriptor) => key;
        }

        public sealed class CountingLongGenerator : KeyGenerator<long>
        {
            private long last;

            public override long NewKey(ColumnDescriptor column) => Interlocked.Increment(ref last);
        }

        //No parameterless constructor: only a service provider can make one.
        public sealed class PrefixOnlyGenerator(string prefix) : KeyGenerator<string>
        {
            public override string NewKey(ColumnDescriptor column) => prefix + "x";
        }

        public sealed class CustomerIdGenerator : KeyGenerator<CustomerId>
        {
            public static readonly CustomerId Value = new(new Guid("01900000-0000-7000-8000-000000000001"));

            public override CustomerId NewKey(ColumnDescriptor column) => Value;
        }

        [Table("KmNotAKey")]
        private sealed class NotAKeyRow
        {
            [Column(Key = KeyType.Key, Length = 10)]
            public string Code { get; set; } = "";

            public int Number { get; set; }
        }

        [Table("KmPlainInt")]
        private sealed class PlainIntKeyRow
        {
            [Column(Key = KeyType.Key)]
            public int Id { get; set; }
        }

        [Table("KmPlainLong")]
        private sealed class PlainLongKeyRow
        {
            [Column(Key = KeyType.Key)]
            public long Id { get; set; }
        }

        [Table("KmPlainGuid")]
        private sealed class PlainGuidKeyRow
        {
            [Column(Key = KeyType.Key)]
            public Guid Id { get; set; }
        }

        [Table("KmPlainString")]
        private sealed class PlainStringKeyRow
        {
            [Column(Key = KeyType.Key, Length = 20)]
            public string Id { get; set; } = "";
        }

        [Table("KmConvention")]
        private sealed class ConventionIdRow
        {
            public int Id { get; set; }
        }

        [Table("KmExplicitDefault")]
        private sealed class ExplicitDefaultRow
        {
            [Column(Key = KeyType.Key, KeySource = KeySource.Default)]
            public int Id { get; set; }
        }

        [Table("KmPlainComposite")]
        private sealed class PlainCompositeRow
        {
            [Column(Key = KeyType.Key)]
            public int OrderId { get; set; }

            [Column(Key = KeyType.Key)]
            public int LineNo { get; set; }
        }

        [Table("KmAuto")]
        private sealed class AutoRow
        {
            [Column(Key = KeyType.AutoGeneratedKey, Length = 40, KeyPrefix = "au_")]
            public string Id { get; set; } = "";
        }

        [Table("KmSelf")]
        private sealed class SelfRow
        {
            [Column(Key = KeyType.SelfGeneratedKey, Length = 40, KeyPrefix = "se_")]
            public string Id { get; set; } = "";
        }

        [Table("KmSelfInt")]
        private sealed class SelfIntRow
        {
            [Column(Key = KeyType.SelfGeneratedKey)]
            public int Id { get; set; }

            [Column(Length = 20)]
            public string Label { get; set; } = "";
        }

        [Table("KmServerInt")]
        private sealed class ServerIntRow
        {
            [Column(KeySource = KeySource.Server)]
            public int Id { get; set; }

            [Column(Length = 20)]
            public string Label { get; set; } = "";
        }

        [Table("KmServerLong")]
        private sealed class ServerLongRow
        {
            [Column(KeySource = KeySource.Server)]
            public long Id { get; set; }

            [Column(Length = 20)]
            public string Label { get; set; } = "";
        }

        [Table("KmServerGuid")]
        private sealed class ServerGuidRow
        {
            [Column(KeySource = KeySource.Server)]
            public Guid Id { get; set; }

            [Column(Length = 20)]
            public string Label { get; set; } = "";
        }

        [Table("KmServerString")]
        private sealed class ServerStringRow
        {
            [Column(KeySource = KeySource.Server, Length = 20)]
            public string Id { get; set; } = "";
        }

        [Table("KmServerComposite")]
        private sealed class ServerCompositeRow
        {
            [Column(KeySource = KeySource.Server)]
            public int Id { get; set; }

            [Column(KeySource = KeySource.Caller)]
            public int Part { get; set; }
        }

        [Table("KmServerWithGenerator")]
        private sealed class ServerWithGeneratorRow
        {
            [Column(KeySource = KeySource.Server, KeyGenerator = typeof(CountingLongGenerator))]
            public long Id { get; set; }
        }

        [Table("KmCallerInt")]
        private sealed class CallerIntRow
        {
            [Column(KeySource = KeySource.Caller)]
            public int Id { get; set; }

            [Column(Length = 20)]
            public string Label { get; set; } = "";
        }

        [Table("KmCallerDouble")]
        private sealed class CallerDoubleRow
        {
            [Column(KeySource = KeySource.Caller)]
            public double Id { get; set; }
        }

        [Table("KmCallerWithGenerator")]
        private sealed class CallerWithGeneratorRow
        {
            [Column(KeySource = KeySource.Caller, KeyGenerator = typeof(GuidV7KeyGenerator))]
            public Guid Id { get; set; }
        }

        [Table("KmGeneratedGuid")]
        private sealed class GeneratedGuidRow
        {
            [Column(KeyGenerator = typeof(GuidV7KeyGenerator))]
            public Guid Id { get; set; }

            [Column(Length = 20)]
            public string Label { get; set; } = "";
        }

        [Table("KmGeneratedExplicit")]
        private sealed class GeneratedExplicitRow
        {
            [Column(KeySource = KeySource.Generator, KeyGenerator = typeof(CountingLongGenerator))]
            public long Id { get; set; }
        }

        [Table("KmNoConstructor")]
        private sealed class NoConstructorRow
        {
            [Column(KeyGenerator = typeof(PrefixOnlyGenerator), Length = 20)]
            public string Id { get; set; } = "";
        }

        [Table("KmNotAGenerator")]
        private sealed class NotAGeneratorRow
        {
            [Column(KeyGenerator = typeof(string), Length = 20)]
            public string Id { get; set; } = "";
        }

        [Table("KmMismatchedGenerator")]
        private sealed class MismatchedGeneratorRow
        {
            [Column(KeyGenerator = typeof(GuidV7KeyGenerator))]
            public long Id { get; set; }
        }

        [Table("KmGeneratorWithoutType")]
        private sealed class GeneratorWithoutTypeRow
        {
            [Column(KeySource = KeySource.Generator)]
            public long Id { get; set; }
        }

        [Table("KmTypedIdGenerated")]
        private sealed class TypedIdGeneratedRow
        {
            [Column(KeyGenerator = typeof(GuidV7KeyGenerator))]
            public CustomerId Id { get; set; }
        }

        [Table("KmTypedIdOwn")]
        private sealed class TypedIdOwnGeneratorRow
        {
            [Column(KeyGenerator = typeof(CustomerIdGenerator))]
            public CustomerId Id { get; set; }
        }

        [Table("KmMixedAuto")]
        private sealed class MixedAutoRow
        {
            [Column(Key = KeyType.AutoGeneratedKey, KeySource = KeySource.Caller, Length = 40)]
            public string Id { get; set; } = "";
        }

        [Table("KmMixedSelf")]
        private sealed class MixedSelfRow
        {
            [Column(Key = KeyType.SelfGeneratedKey, KeyGenerator = typeof(GuidV7KeyGenerator))]
            public Guid Id { get; set; }
        }

        [Table("KmUndefinedSource")]
        private sealed class UndefinedSourceRow
        {
            [Column(KeySource = (KeySource)9)]
            public int Id { get; set; }
        }

        [Table("KmMixedComposite")]
        private sealed class MixedCompositeRow
        {
            [Column(KeyGenerator = typeof(CountingLongGenerator))]
            public long Batch { get; set; }

            [Column(KeySource = KeySource.Caller, Length = 20)]
            public string Code { get; set; } = "";

            [Column(Length = 20)]
            public string Label { get; set; } = "";
        }

        [Table("KmSourceOnly")]
        private sealed class SourceOnlyRow
        {
            public int Id { get; set; }

            [Column(KeySource = KeySource.Caller, Length = 20)]
            public string Code { get; set; } = "";
        }

        [Table("KmTwoGenerators")]
        private sealed class TwoGeneratorsRow
        {
            [Column(KeyGenerator = typeof(GuidV7KeyGenerator))]
            public Guid Id { get; set; }

            [Column(KeyGenerator = typeof(CountingLongGenerator))]
            public long Batch { get; set; }
        }

        #endregion
    }
}
