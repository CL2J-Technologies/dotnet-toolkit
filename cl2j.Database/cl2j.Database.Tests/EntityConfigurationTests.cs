using System.Data;
using System.Reflection;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Configuration;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;
using cl2j.Database.Exceptions;
using cl2j.Database.Helpers;
using cl2j.Database.Keys;
using cl2j.Database.SqlServer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     A model described in code, per database: <c>Entity&lt;T&gt;</c> records settings that the
    ///     descriptor merges over the attributes, setting by setting. Code wins, then the attribute,
    ///     then the default. A type configured nowhere is described exactly as before.
    /// </summary>
    public class EntityConfigurationTests
    {
        private const string ConnectionString = "Server=localhost;Database=Test";

        private static ServiceProvider Container(Action<IDatabaseBuilder> configure, Action<IServiceCollection>? register = null)
        {
            var services = new ServiceCollection();
            configure(services.AddSqlServerDatabase(o => o.ConnectionString = ConnectionString));
            register?.Invoke(services);
            return services.BuildServiceProvider();
        }

        private static ICommandBuilder Builder(Action<IDatabaseBuilder> configure, Action<IServiceCollection>? register = null)
        {
            var provider = Container(configure, register);
            return provider.GetRequiredService<ICommandBuilder>();
        }

        private static TableDescriptor Describe<T>(Action<IDatabaseBuilder> configure, Action<IServiceCollection>? register = null)
            => TableDescriptorFactory.Create(typeof(T), Builder(configure, register).DatabaseFormatter);

        private static ColumnDescriptor Column<T>(TableDescriptor table, string property)
            => table.Columns.Single(c => c.Property.Name == property);

        private static string Normalise(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

        #region Column settings

        [Fact]
        public void Each_setting_of_a_column_reaches_the_descriptor()
        {
            var table = Describe<EcPlainOrder>(b => b.Entity<EcPlainOrder>(e => e.Column(o => o.Note)
                .Name("Remark")
                .TypeName("nvarchar(33)")
                .Length(33)
                .Decimals(2)
                .Required()
                .Json()
                .Default("'none'")
                .ForeignKey("FK_Remarks", "Remarks", "Code", "ref")));

            var column = Column<EcPlainOrder>(table, nameof(EcPlainOrder.Note));

            Assert.Equal("Remark", column.Name);
            Assert.Equal("[Remark]", column.NameFormatted);
            Assert.Equal("nvarchar(33)", column.TypeName);
            Assert.Equal(33, column.Length);
            Assert.Equal(2, column.Decimals);
            Assert.True(column.Required);
            Assert.True(column.Json);
            Assert.Equal("'none'", column.Default);
            Assert.Equal(new ColumnForeignKey("FK_Remarks", "Remarks", "Code", "ref"), column.ForeignKey);
            Assert.False(column.IsKey);
        }

        [Fact]
        public void A_type_hook_that_reads_the_attribute_of_a_column_sees_the_settings_given_in_code()
        {
            //A 6.7 type mapper reads column.ColumnAttribute.Length (docs/extending.md): the attribute a
            //configured column carries is the merged one.
            var table = Describe<EcAttributedRow>(b => b.Entity<EcAttributedRow>(e => e.Column(o => o.Text).Name("CodeText").Length(25)));

            var attribute = Column<EcAttributedRow>(table, nameof(EcAttributedRow.Text)).ColumnAttribute;

            Assert.Equal("CodeText", attribute.Name);
            Assert.Equal(25, attribute.Length);
            Assert.Equal("nvarchar(10)", attribute.TypeName);
            Assert.Equal(1, attribute.Decimals);
        }

        [Fact]
        public void Code_wins_over_each_member_of_the_attribute()
        {
            var table = Describe<EcAttributedRow>(b => b.Entity<EcAttributedRow>(e =>
            {
                e.Column(o => o.Text)
                    .Name("CodeText")
                    .TypeName("nvarchar(20)")
                    .Length(20)
                    .Decimals(3)
                    .Default("'b'")
                    .ForeignKey("FK_Code", "CodeRef", "Code");
                e.Column(o => o.Flags).Required(false).Json(false);
                e.Column(o => o.Plain).Required().Json();
            }));

            var text = Column<EcAttributedRow>(table, nameof(EcAttributedRow.Text));
            Assert.Equal("CodeText", text.Name);
            Assert.Equal("nvarchar(20)", text.TypeName);
            Assert.Equal(20, text.Length);
            Assert.Equal(3, text.Decimals);
            Assert.Equal("'b'", text.Default);
            Assert.Equal(new ColumnForeignKey("FK_Code", "CodeRef", "Code", null), text.ForeignKey);

            var flags = Column<EcAttributedRow>(table, nameof(EcAttributedRow.Flags));
            Assert.False(flags.Required);
            Assert.False(flags.Json);

            var plain = Column<EcAttributedRow>(table, nameof(EcAttributedRow.Plain));
            Assert.True(plain.Required);
            Assert.True(plain.Json);
        }

        [Fact]
        public void A_setting_the_code_leaves_out_keeps_the_attribute_and_an_unconfigured_type_is_unchanged()
        {
            var configured = Describe<EcAttributedRow>(b => b.Entity<EcAttributedRow>(e => e.Column(o => o.Text).Length(40)));
            var plain = Describe<EcAttributedRow>(_ => { });

            var text = Column<EcAttributedRow>(configured, nameof(EcAttributedRow.Text));
            Assert.Equal(40, text.Length);
            Assert.Equal("AttrText", text.Name);
            Assert.Equal("nvarchar(10)", text.TypeName);
            Assert.Equal(1, text.Decimals);
            Assert.Equal("'a'", text.Default);
            Assert.Equal(new ColumnForeignKey("FK_Attr", "AttrRef", "Id", "attr"), text.ForeignKey);

            //Described without configuration, every column is what the attributes say, and an
            //unconfigured column keeps the attribute on its property.
            var unconfigured = Column<EcAttributedRow>(configured, nameof(EcAttributedRow.Visible));
            Assert.Equal("Kept", unconfigured.ColumnAttribute.Name);
            Assert.Equal(30, unconfigured.Length);
            Assert.Equal(
                "AttrText Column[Name=AttrText, TypeName=nvarchar(10), Key=None, Required=False, Json=False, Length=10, Decimals=1, Default='a']",
                Column<EcAttributedRow>(plain, nameof(EcAttributedRow.Text)).ToString());
            Assert.False(plain.IsConfiguredInCode);
            Assert.True(configured.IsConfiguredInCode);
        }

        [Fact]
        public void Column_includes_a_property_the_attribute_ignores_and_Ignore_excludes_one_it_maps()
        {
            var table = Describe<EcAttributedRow>(b => b.Entity<EcAttributedRow>(e =>
            {
                e.Column(o => o.Hidden);
                e.Ignore(o => o.Visible);
            }));

            Assert.Contains(table.Columns, c => c.Name == nameof(EcAttributedRow.Hidden));
            Assert.DoesNotContain(table.Columns, c => c.Property.Name == nameof(EcAttributedRow.Visible));
        }

        [Fact]
        public void Several_Entity_calls_accumulate_and_the_last_call_wins_for_one_setting()
        {
            var table = Describe<EcPlainOrder>(b => b
                .Entity<EcPlainOrder>(e =>
                {
                    e.Column(o => o.Note).Length(10).Required();
                    e.Ignore(o => o.Label);
                })
                .Entity<EcPlainOrder>(e =>
                {
                    e.Column(o => o.Note).Length(20);
                    e.Column(o => o.Label);
                }));

            var note = Column<EcPlainOrder>(table, nameof(EcPlainOrder.Note));
            Assert.Equal(20, note.Length);
            Assert.True(note.Required);
            Assert.Contains(table.Columns, c => c.Name == nameof(EcPlainOrder.Label));
        }

        [Fact]
        public void The_length_and_decimals_given_in_code_reach_create_table_for_a_decimal_and_a_json_column()
        {
            var builder = Builder(b => b.Entity<EcPlainOrder>(e =>
            {
                e.Column(o => o.Amount).Length(10).Decimals(3);
                e.Column(o => o.Lines).Json().Length(200);
                e.Ignore(o => o.Total);
            }));

            var text = Normalise(builder.CreateTableStatement(typeof(EcPlainOrder)).Text);

            Assert.Contains("[Amount] decimal(10,3)", text, StringComparison.Ordinal);
            Assert.Contains("[Lines] nvarchar(200)", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Total", text, StringComparison.Ordinal);
        }

        #endregion

        #region Table

        [Fact]
        public void A_table_given_in_code_wins_over_the_attribute_and_digests_the_name_of_an_attribute_foreign_key()
        {
            var builder = Builder(b => b.Entity<EcAttributedRow>(e => e.Table("CodeTable", "code")));

            var table = TableDescriptorFactory.Create(typeof(EcAttributedRow), builder.DatabaseFormatter);
            var text = builder.CreateTableStatement(typeof(EcAttributedRow)).Text;

            Assert.Equal("CodeTable", table.Name);
            Assert.Equal("code", table.Schema);
            Assert.Equal("[code].[CodeTable]", table.NameFormatted);
            //Another table than the one [Table] declares, as with MapTable: a second table made from
            //the type on the same server must not claim the name the attribute gives.
            Assert.Contains("CONSTRAINT [FK_Attr_", text, StringComparison.Ordinal);
            Assert.DoesNotContain("[FK_Attr]", text, StringComparison.Ordinal);
        }

        [Fact]
        public void A_foreign_key_named_in_code_is_used_as_given_in_the_table_of_its_database_and_digested_in_a_view_of_another()
        {
            var builder = Builder(b => b.Entity<EcAttributedRow>(e =>
            {
                e.Table("CodeTable");
                e.Column(o => o.Text).ForeignKey("FK_Code", "CodeRef", "Code");
            }));
            var formatter = builder.DatabaseFormatter;
            var table = TableDescriptorFactory.Create(typeof(EcAttributedRow), formatter);

            var own = builder.CreateTableStatement(typeof(EcAttributedRow)).Text;
            var view = ((RelationalCommandBuilder)builder).GetCreateTableStatement(table.MoveTo(new TableName("Archive", null), formatter)).Text;

            Assert.Contains("CONSTRAINT [FK_Code] FOREIGN KEY", own, StringComparison.Ordinal);
            Assert.Contains("CONSTRAINT [FK_Code_", view, StringComparison.Ordinal);
            Assert.DoesNotContain("[FK_Code]", view, StringComparison.Ordinal);
        }

        [Fact]
        public void A_table_given_in_code_without_a_schema_keeps_none()
        {
            var table = Describe<EcAttributedRow>(b => b.Entity<EcAttributedRow>(e => e.Table("CodeTable")));

            Assert.Equal("[CodeTable]", table.NameFormatted);
            Assert.Null(table.Schema);
        }

        [Fact]
        public void MapTable_and_a_table_given_in_code_for_the_same_type_fail_when_the_database_is_created()
        {
            using var provider = Container(b => b
                .MapTable<EcPlainOrder>("Mapped")
                .Entity<EcPlainOrder>(e => e.Table("Configured")));

            var exception = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<ICommandBuilder>());

            Assert.Contains(nameof(EcPlainOrder), exception.Message, StringComparison.Ordinal);
            Assert.Contains("MapTable", exception.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void MapTable_beside_a_configuration_that_names_no_table_is_kept()
        {
            var table = Describe<EcPlainOrder>(b => b
                .MapTable<EcPlainOrder>("Mapped")
                .Entity<EcPlainOrder>(e => e.Column(o => o.Note).Length(5)));

            Assert.Equal("Mapped", table.Name);
            Assert.Equal(5, Column<EcPlainOrder>(table, nameof(EcPlainOrder.Note)).Length);
        }

        #endregion

        #region Keys

        [Fact]
        public void Several_Key_calls_make_a_composite_key_in_the_order_the_properties_are_declared()
        {
            var table = Describe<EcPlainOrder>(b => b.Entity<EcPlainOrder>(e =>
            {
                e.Key(o => o.Note);
                e.Key(o => o.Label);
            }));

            Assert.Equal([nameof(EcPlainOrder.Label), nameof(EcPlainOrder.Note)], table.Keys.Select(k => k.Name));
            Assert.All(table.Keys, k => Assert.Equal(KeySource.Caller, k.KeySource));
            Assert.All(table.Keys, k => Assert.True(k.IsPartOfCompositeKey));
            //A key is declared: the Id convention does not apply.
            Assert.False(Column<EcPlainOrder>(table, nameof(EcPlainOrder.Id)).IsKey);
        }

        [Fact]
        public void A_key_given_in_code_joins_the_keys_the_attributes_declare()
        {
            var table = Describe<EcAttributedRow>(b => b.Entity<EcAttributedRow>(e => e.Key(o => o.Visible)));

            Assert.Equal([nameof(EcAttributedRow.Code), "Kept"], table.Keys.Select(k => k.Name));
        }

        [Fact]
        public void Without_a_key_in_code_or_in_the_attributes_the_Id_convention_applies()
        {
            var table = Describe<EcPlainOrder>(b => b.Entity<EcPlainOrder>(e => e.Column(o => o.Note).Length(5)));

            var key = Assert.Single(table.Keys);
            Assert.Equal(nameof(EcPlainOrder.Id), key.Name);
            Assert.Equal(KeySource.Server, key.KeySource);
        }

        [Fact]
        public void Each_source_of_a_key_given_in_code_reaches_the_descriptor()
        {
            var generator = new GuidV7KeyGenerator();

            var server = Describe<EcIntRow>(b => b.Entity<EcIntRow>(e => e.Key(o => o.Number).FromServer())).Keys.Single();
            var caller = Describe<EcIntRow>(b => b.Entity<EcIntRow>(e => e.Key(o => o.Number).FromCaller())).Keys.Single();
            var generated = Describe<EcPlainOrder>(b => b.Entity<EcPlainOrder>(e => e.Key(o => o.Id).Generated(generator))).Keys.Single();
            var callerWithGenerator = Describe<EcPlainOrder>(b => b.Entity<EcPlainOrder>(e => e.Key(o => o.Id).FromCaller().Generated(generator))).Keys.Single();

            Assert.Equal(KeySource.Server, server.KeySource);
            Assert.Null(server.KeyGenerator);
            Assert.Equal(KeySource.Caller, caller.KeySource);
            Assert.Null(caller.KeyGenerator);
            Assert.Equal(KeySource.Generator, generated.KeySource);
            Assert.Same(generator, generated.KeyGenerator);
            Assert.Equal(KeySource.Caller, callerWithGenerator.KeySource);
            Assert.Same(generator, callerWithGenerator.KeyGenerator);
        }

        [Fact]
        public void A_generator_type_is_taken_from_the_service_provider_of_the_database_when_registered_there()
        {
            var registered = new EcCountingGenerator(500);

            var key = Describe<EcLongRow>(
                b => b.Entity<EcLongRow>(e => e.Key(o => o.Id).Generated<EcCountingGenerator>()),
                services => services.AddSingleton(registered)).Keys.Single();

            Assert.Equal(KeySource.Generator, key.KeySource);
            Assert.Same(registered, key.KeyGenerator);
        }

        [Fact]
        public void A_generator_type_that_is_not_registered_is_made_with_the_services_of_the_database()
        {
            var key = Describe<EcLongRow>(
                b => b.Entity<EcLongRow>(e => e.Key(o => o.Id).Generated<EcSeededGenerator>()),
                services => services.AddSingleton(new EcSeed(40))).Keys.Single();

            var generator = Assert.IsType<EcSeededGenerator>(key.KeyGenerator);
            Assert.Equal(41L, generator.NewKey(key));
        }

        [Fact]
        public void A_generator_type_that_cannot_be_made_fails_when_the_database_is_created()
        {
            using var provider = Container(b => b.Entity<EcLongRow>(e => e.Key(o => o.Id).Generated<EcSeededGenerator>()));

            var exception = Assert.Throws<DatabaseException>(() => provider.GetRequiredService<ICommandBuilder>());

            Assert.Contains("EcLongRow.Id", exception.Message, StringComparison.Ordinal);
            Assert.Contains(nameof(EcSeededGenerator), exception.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void A_key_source_given_in_code_replaces_the_declaration_of_the_property()
        {
            //The attribute names a generator: the code's source replaces all of it.
            var caller = Describe<EcLegacyKeyRow>(b => b.Entity<EcLegacyKeyRow>(e => e.Key(o => o.Id).FromCaller())).Keys.Single();
            var generated = Describe<EcLegacyKeyRow>(b => b.Entity<EcLegacyKeyRow>(e => e.Key(o => o.Id).Generated(new PrefixedStringKeyGenerator("new_")))).Keys.Single();

            Assert.Equal(KeySource.Caller, caller.KeySource);
            Assert.Null(caller.KeyGenerator);
            Assert.Null(caller.ColumnAttribute.KeyGenerator);
            Assert.Equal(40, caller.Length);
            Assert.Equal(KeySource.Generator, generated.KeySource);
            Assert.StartsWith("new_", (string)generated.KeyGenerator!.NewKey(generated), StringComparison.Ordinal);
        }

        [Fact]
        public void A_key_given_in_code_without_a_source_keeps_the_declaration_of_the_attribute()
        {
            var key = Describe<EcLegacyKeyRow>(b => b.Entity<EcLegacyKeyRow>(e => e.Key(o => o.Id))).Keys.Single();

            Assert.Equal(KeySource.Generator, key.KeySource);
            Assert.StartsWith("old_", (string)key.KeyGenerator!.NewKey(key), StringComparison.Ordinal);
        }

        [Fact]
        public void FromServer_on_a_string_key_fails_when_the_database_is_created()
        {
            using var provider = Container(b => b.Entity<EcPlainOrder>(e => e.Key(o => o.Label).FromServer()));

            var exception = Assert.Throws<DatabaseException>(() => provider.GetRequiredService<ICommandBuilder>());

            Assert.Contains("EcPlainOrder.Label", exception.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void A_server_key_with_a_generator_fails_as_its_attribute_does()
        {
            using var provider = Container(b => b.Entity<EcPlainOrder>(e => e.Key(o => o.Id).FromServer().Generated(new GuidV7KeyGenerator())));

            var exception = Assert.Throws<DatabaseException>(() => provider.GetRequiredService<ICommandBuilder>());

            Assert.Contains("EcPlainOrder.Id", exception.Message, StringComparison.Ordinal);
            Assert.Contains("takes no KeyGenerator", exception.Message, StringComparison.Ordinal);
        }

        #endregion

        #region Arguments

        [Fact]
        public void An_expression_that_is_not_a_direct_access_to_a_public_readable_property_throws_at_the_call()
        {
            var builder = new ServiceCollection().AddSqlServerDatabase(o => o.ConnectionString = ConnectionString);

            Assert.Throws<ArgumentException>(() => builder.Entity<EcPlainOrder>(e => e.Column(o => o.Label.Length))).AssertParameter("property");
            Assert.Throws<ArgumentException>(() => builder.Entity<EcPlainOrder>(e => e.Column(o => o.Field))).AssertParameter("property");
            Assert.Throws<ArgumentException>(() => builder.Entity<EcPlainOrder>(e => e.Column<object>(o => o.Amount))).AssertParameter("property");
            Assert.Throws<ArgumentException>(() => builder.Entity<EcPlainOrder>(e => e.Key(o => 1))).AssertParameter("property");
            Assert.Throws<ArgumentException>(() => builder.Entity<EcPlainOrder>(e => e.Ignore(o => o.ToString()))).AssertParameter("property");
            Assert.Throws<ArgumentException>(() => builder.Entity<EcPlainOrder>(e => e.Column(o => EcPlainOrder.Shared))).AssertParameter("property");
            Assert.Throws<ArgumentNullException>(() => builder.Entity<EcPlainOrder>(e => e.Column<string>(null!))).AssertParameter("property");

            var row = System.Linq.Expressions.Expression.Parameter(typeof(EcWriteMostlyRow), "r");
            var privateGetter = System.Linq.Expressions.Expression.Lambda<Func<EcWriteMostlyRow, string>>(
                System.Linq.Expressions.Expression.Property(row, nameof(EcWriteMostlyRow.Value)), row);
            Assert.Throws<ArgumentException>(() => builder.Entity<EcWriteMostlyRow>(e => e.Column(privateGetter))).AssertParameter("property");

            //Another parameter than the lambda's own.
            var order = System.Linq.Expressions.Expression.Parameter(typeof(EcPlainOrder), "o");
            var other = System.Linq.Expressions.Expression.Parameter(typeof(EcPlainOrder), "other");
            var foreign = System.Linq.Expressions.Expression.Lambda<Func<EcPlainOrder, string>>(
                System.Linq.Expressions.Expression.Property(other, nameof(EcPlainOrder.Note)), order);
            Assert.Throws<ArgumentException>(() => builder.Entity<EcPlainOrder>(e => e.Column(foreign))).AssertParameter("property");
        }

        public static TheoryData<string, Action<ColumnBuilder<EcPlainOrder>>> InvalidColumnSettings => new()
        {
            { "name", c => c.Name(" ") },
            { "name", c => c.Name(null!) },
            { "typeName", c => c.TypeName("") },
            { "value", c => c.Default("") },
            { "length", c => c.Length(-1) },
            { "decimals", c => c.Decimals(-1) },
            { "name", c => c.ForeignKey(" ", "Ref", "Id") },
            { "referenceTable", c => c.ForeignKey("FK", "", "Id") },
            { "referenceField", c => c.ForeignKey("FK", "Ref", "") },
            { "referenceSchema", c => c.ForeignKey("FK", "Ref", "Id", " ") },
        };

        [Theory]
        [MemberData(nameof(InvalidColumnSettings))]
        public void An_invalid_column_setting_throws_at_the_call(string parameter, Action<ColumnBuilder<EcPlainOrder>> setting)
        {
            var builder = new ServiceCollection().AddSqlServerDatabase(o => o.ConnectionString = ConnectionString);

            Assert.ThrowsAny<ArgumentException>(() => builder.Entity<EcPlainOrder>(e => setting(e.Column(o => o.Note)))).AssertParameter(parameter);
        }

        [Fact]
        public void The_other_invalid_arguments_throw_at_the_call()
        {
            var builder = new ServiceCollection().AddSqlServerDatabase(o => o.ConnectionString = ConnectionString);

            Assert.Throws<ArgumentNullException>(() => ((IDatabaseBuilder)null!).Entity<EcPlainOrder>(_ => { })).AssertParameter("builder");
            Assert.Throws<ArgumentNullException>(() => builder.Entity<EcPlainOrder>(null!)).AssertParameter("configure");
            Assert.ThrowsAny<ArgumentException>(() => builder.Entity<EcPlainOrder>(e => e.Table(" "))).AssertParameter("name");
            Assert.ThrowsAny<ArgumentException>(() => builder.Entity<EcPlainOrder>(e => e.Table("T", ""))).AssertParameter("schema");
            Assert.Throws<ArgumentNullException>(() => builder.Entity<EcPlainOrder>(e => e.Key(o => o.Id).Generated(null!))).AssertParameter("generator");
        }

        #endregion

        #region Databases

        [Fact]
        public void Each_database_keeps_its_own_configuration()
        {
            var services = new ServiceCollection();
            services.AddSqlServerDatabase(o => o.ConnectionString = ConnectionString)
                .Entity<EcPlainOrder>(e => e.Column(o => o.Note).Name("DefaultNote"));
            services.AddSqlServerDatabase("europe", o => o.ConnectionString = ConnectionString)
                .Entity<EcPlainOrder>(e => e.Column(o => o.Note).Name("EuropeNote"));
            services.AddSqlServerDatabase("plain", o => o.ConnectionString = ConnectionString);
            using var provider = services.BuildServiceProvider();

            string NoteOf(ICommandBuilder builder)
                => Column<EcPlainOrder>(TableDescriptorFactory.Create(typeof(EcPlainOrder), builder.DatabaseFormatter), nameof(EcPlainOrder.Note)).Name;

            Assert.Equal("DefaultNote", NoteOf(provider.GetRequiredService<ICommandBuilder>()));
            Assert.Equal("EuropeNote", NoteOf(provider.GetRequiredKeyedService<ICommandBuilder>("europe")));
            Assert.Equal("Note", NoteOf(provider.GetRequiredKeyedService<ICommandBuilder>("plain")));
        }

        [Fact]
        public void A_configuration_needs_a_command_builder_that_can_serve_it()
        {
            var services = new ServiceCollection();
            services.AddDatabaseProvider(
                    null,
                    options => options.ConnectionString = "recording",
                    () => ForeignCommandBuilder.Around(new TestProviderCommandBuilder()),
                    (options, builder, logger) => new RecordingDatabase(builder, options, logger))
                .Entity<EcPlainOrder>(e => e.Column(o => o.Note).Length(5));
            using var provider = services.BuildServiceProvider();

            var exception = Assert.Throws<DatabaseException>(() => provider.GetRequiredService<ICommandBuilder>());

            Assert.Contains("entity configuration", exception.Message, StringComparison.OrdinalIgnoreCase);
        }

        #endregion

        #region Host start

        private static IHost Host(Action<IServiceCollection> register) => new HostBuilder().ConfigureServices(register).Build();

        [Fact]
        public async Task An_invalid_model_stops_the_host_at_start_with_the_validation_of_the_options()
        {
            using var host = Host(s => s.AddSqlServerDatabase(o => o.ConnectionString = ConnectionString)
                .Entity<EcPlainOrder>(e => e.Key(o => o.Label).FromServer()));

            var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync(TestContext.Current.CancellationToken));

            Assert.Contains(exception.Failures, f => f.Contains("EcPlainOrder.Label", StringComparison.Ordinal));
        }

        [Fact]
        public async Task An_invalid_model_of_a_named_database_and_a_table_named_twice_stop_the_host_at_start()
        {
            using var invalid = Host(s => s.AddSqlServerDatabase("europe", o => o.ConnectionString = ConnectionString)
                .Entity<EcLongRow>(e => e.Key(o => o.Id).Generated<EcSeededGenerator>()));
            using var twice = Host(s => s.AddSqlServerDatabase(o => o.ConnectionString = ConnectionString)
                .MapTable<EcPlainOrder>("Mapped")
                .Entity<EcPlainOrder>(e => e.Table("Configured")));

            var invalidException = await Assert.ThrowsAsync<OptionsValidationException>(() => invalid.StartAsync(TestContext.Current.CancellationToken));
            var twiceException = await Assert.ThrowsAsync<OptionsValidationException>(() => twice.StartAsync(TestContext.Current.CancellationToken));

            Assert.Contains(invalidException.Failures, f => f.Contains("EcLongRow.Id", StringComparison.Ordinal));
            Assert.Contains(twiceException.Failures, f => f.Contains("MapTable", StringComparison.Ordinal));
        }

        [Fact]
        public async Task A_valid_model_lets_the_host_start_and_each_database_checks_only_its_own()
        {
            using var host = Host(s =>
            {
                s.AddSqlServerDatabase(o => o.ConnectionString = ConnectionString);
                s.AddSqlServerDatabase("europe", o => o.ConnectionString = ConnectionString)
                    .Entity<EcPlainOrder>(e => e.Column(o => o.Note).Length(5));
            });

            await host.StartAsync(TestContext.Current.CancellationToken);
            await host.StopAsync(TestContext.Current.CancellationToken);

            var table = TableDescriptorFactory.Create(typeof(EcPlainOrder), host.Services.GetRequiredKeyedService<ICommandBuilder>("europe").DatabaseFormatter);
            Assert.Equal(5, Column<EcPlainOrder>(table, nameof(EcPlainOrder.Note)).Length);
        }

        #endregion

        #region The attribute a column carries

        private static ColumnAttribute DefaultColumnAttribute()
            => (ColumnAttribute)typeof(TableDescriptorFactory).GetField("DefaultColumnAttribute", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;

        [Fact]
        public void A_configured_column_carries_a_copy_and_the_shared_default_of_another_type_is_untouched()
        {
            var shared = DefaultColumnAttribute();
            var configured = Describe<EcIntRow>(b => b.Entity<EcIntRow>(e => e.Column(o => o.Label).Name("Caption").Length(70).Required()));
            var other = TableDescriptorFactory.Create(typeof(EcPlainOrder), Builder(_ => { }).DatabaseFormatter);

            var copy = Column<EcIntRow>(configured, nameof(EcIntRow.Label)).ColumnAttribute;
            Assert.NotSame(shared, copy);
            Assert.Same(shared, Column<EcIntRow>(configured, nameof(EcIntRow.Number)).ColumnAttribute);
            Assert.Same(shared, Column<EcPlainOrder>(other, nameof(EcPlainOrder.Note)).ColumnAttribute);
            Assert.Equal(string.Empty, shared.Name);
            Assert.Equal(0, shared.Length);
            Assert.False(shared.Required);
            Assert.False(shared.IsKey);
        }

        [Fact]
        public void Two_databases_configuring_one_type_differently_each_see_their_own_attribute()
        {
            var services = new ServiceCollection();
            services.AddSqlServerDatabase(o => o.ConnectionString = ConnectionString)
                .Entity<EcAttributedRow>(e => e.Column(o => o.Text).Length(11));
            services.AddSqlServerDatabase("europe", o => o.ConnectionString = ConnectionString)
                .Entity<EcAttributedRow>(e => e.Column(o => o.Text).Length(22));
            using var provider = services.BuildServiceProvider();

            ColumnAttribute AttributeOf(ICommandBuilder builder)
                => Column<EcAttributedRow>(TableDescriptorFactory.Create(typeof(EcAttributedRow), builder.DatabaseFormatter), nameof(EcAttributedRow.Text)).ColumnAttribute;
            var first = AttributeOf(provider.GetRequiredService<ICommandBuilder>());
            var second = AttributeOf(provider.GetRequiredKeyedService<ICommandBuilder>("europe"));

            Assert.Equal(11, first.Length);
            Assert.Equal(22, second.Length);
            Assert.NotSame(first, second);
            //The attribute on the property is read again, and is what it always was.
            Assert.Equal(10, typeof(EcAttributedRow).GetProperty(nameof(EcAttributedRow.Text))!.GetCustomAttribute<ColumnAttribute>()!.Length);
        }

        [Fact]
        public void The_copy_carries_every_member_the_code_leaves_out_the_key_generator_included()
        {
            var legacy = Column<EcLegacyKeyRow>(Describe<EcLegacyKeyRow>(b => b.Entity<EcLegacyKeyRow>(e => e.Column(o => o.Id).Required())), nameof(EcLegacyKeyRow.Id)).ColumnAttribute;
            var text = Column<EcAttributedRow>(Describe<EcAttributedRow>(b => b.Entity<EcAttributedRow>(e => e.Column(o => o.Text).Required())), nameof(EcAttributedRow.Text)).ColumnAttribute;
            var generated = Column<EcGeneratedKeyRow>(Describe<EcGeneratedKeyRow>(b => b.Entity<EcGeneratedKeyRow>(e => e.Column(o => o.Id).Name("Key"))), nameof(EcGeneratedKeyRow.Id)).ColumnAttribute;

            Assert.Equal(typeof(EcOldKeys), legacy.KeyGenerator);
            Assert.Equal(40, legacy.Length);
            Assert.True(legacy.Required);

            Assert.Equal("AttrText", text.Name);
            Assert.Equal("nvarchar(10)", text.TypeName);
            Assert.Equal(10, text.Length);
            Assert.Equal(1, text.Decimals);
            Assert.Equal("'a'", text.Default);
            Assert.False(text.Json);
            Assert.True(text.Required);
            Assert.False(text.IsKey);
            Assert.Equal(KeySource.Default, text.KeySource);
            Assert.Null(text.KeyGenerator);

            Assert.Equal("Key", generated.Name);
            Assert.Equal(KeySource.Caller, generated.KeySource);
            Assert.Equal(typeof(GuidV7KeyGenerator), generated.KeyGenerator);
            Assert.False(generated.Json);
        }

        [Fact]
        public void A_column_the_code_does_not_configure_carries_the_attribute_of_its_property_itself()
        {
            //The runtime makes a new attribute object on every read, so the instance cannot be
            //compared with one read here: a derived attribute class shows it is not a copy.
            var configured = Describe<EcCustomAttributeRow>(b => b.Entity<EcCustomAttributeRow>(e => e.Column(o => o.Other).Length(9)));
            var plain = Describe<EcCustomAttributeRow>(_ => { });

            var fromConfigured = Assert.IsType<EcCustomColumnAttribute>(Column<EcCustomAttributeRow>(configured, nameof(EcCustomAttributeRow.Custom)).ColumnAttribute);
            Assert.IsType<EcCustomColumnAttribute>(Column<EcCustomAttributeRow>(plain, nameof(EcCustomAttributeRow.Custom)).ColumnAttribute);
            Assert.Equal(12, fromConfigured.Length);
            Assert.Same(DefaultColumnAttribute(), Column<EcCustomAttributeRow>(plain, nameof(EcCustomAttributeRow.Other)).ColumnAttribute);
            Assert.IsNotType<EcCustomColumnAttribute>(Column<EcCustomAttributeRow>(configured, nameof(EcCustomAttributeRow.Other)).ColumnAttribute);
        }

        #endregion

        #region Readers

        private static DataTable Rows(string caption, string data)
        {
            var table = new DataTable();
            table.Columns.Add("Id", typeof(int));
            table.Columns.Add(caption, typeof(string));
            table.Columns.Add("Data", typeof(string));
            table.Rows.Add(7, "caption", data);
            return table;
        }

        private static T ReadFirst<T>(DbRowReader<T> reader, DataTable table)
        {
            using var data = table.CreateDataReader();
            var ordinals = reader.GetOrdinals(data);
            Assert.True(data.Read());
            return reader.Read(data, ordinals);
        }

        [Fact]
        public void A_type_whose_reads_the_code_does_not_change_keeps_its_generated_reader()
        {
            var plain = Describe<EcReadableRow>(_ => { });
            var resized = Describe<EcReadableRow>(b => b.Entity<EcReadableRow>(e =>
            {
                e.Table("Resized");
                e.Column(o => o.Caption).Length(80);
            }));

            Assert.True(DbReaderExtensions.GetRowReader<EcReadableRow>(plain).IsGenerated);
            Assert.True(DbReaderExtensions.GetRowReader<EcReadableRow>(resized).IsGenerated);
        }

        [Fact]
        public void A_type_whose_json_setting_is_changed_in_code_is_read_by_the_run_time_reader()
        {
            var table = Describe<EcReadableRow>(b => b.Entity<EcReadableRow>(e => e.Column(o => o.Data).Json()));

            var reader = DbReaderExtensions.GetRowReader<EcReadableRow>(table);

            Assert.False(reader.IsGenerated);
            Assert.Equal("text", ReadFirst(reader, Rows("Caption", "\"text\"")).Data);
        }

        [Fact]
        public void A_type_whose_column_name_is_changed_in_code_is_read_by_the_run_time_reader()
        {
            var table = Describe<EcReadableRow>(b => b.Entity<EcReadableRow>(e => e.Column(o => o.Caption).Name("Title")));

            var reader = DbReaderExtensions.GetRowReader<EcReadableRow>(table);

            Assert.False(reader.IsGenerated);
            Assert.Equal("caption", ReadFirst(reader, Rows("Title", "d")).Caption);
        }

        [Fact]
        public void Two_databases_read_one_type_each_through_its_own_mapping()
        {
            //The plain database is read first: the reader it gets is the generated one, kept for the
            //type. The configured database must not be handed it.
            var plain = Describe<EcSharedReadRow>(_ => { });
            var renamed = Describe<EcSharedReadRow>(b => b.Entity<EcSharedReadRow>(e => e.Column(o => o.Caption).Name("Title")));

            var plainReader = DbReaderExtensions.GetRowReader<EcSharedReadRow>(plain);
            var renamedReader = DbReaderExtensions.GetRowReader<EcSharedReadRow>(renamed);

            Assert.True(plainReader.IsGenerated);
            Assert.False(renamedReader.IsGenerated);
            Assert.Equal("caption", ReadFirst(plainReader, Rows("Caption", "d")).Caption);
            Assert.Equal("caption", ReadFirst(renamedReader, Rows("Title", "d")).Caption);
        }

        #endregion
    }

#pragma warning disable CA1051 // A public field, for an expression that is refused.
    /// <summary>No cl2j attribute: described in code only.</summary>
    public sealed class EcPlainOrder
    {
        public static string Shared { get; set; } = string.Empty;

        public string Field = string.Empty;

        public Guid Id { get; set; }

        public string Label { get; set; } = string.Empty;

        public decimal Amount { get; set; }

        public List<string> Lines { get; set; } = [];

        public string Note { get; set; } = string.Empty;

        public int Total => Lines.Count;
    }

    public sealed class EcWriteMostlyRow
    {
        //Its getter is private: no lambda outside the class can read it, a built expression can.
        public string Value { private get; set; } = string.Empty;

        public override string ToString() => Value;
    }
#pragma warning restore CA1051

    [Table("EcAttributed", Schema = "attr")]
    public sealed class EcAttributedRow
    {
        [Column(IsKey = true, Length = 20)]
        public string Code { get; set; } = string.Empty;

        [Column(Name = "AttrText", TypeName = "nvarchar(10)", Length = 10, Decimals = 1, Default = "'a'")]
        [ForeignKey("FK_Attr", "AttrRef", "Id", "attr")]
        public string Text { get; set; } = string.Empty;

        [Column(Required = true, Json = true)]
        public string Flags { get; set; } = string.Empty;

        public string Plain { get; set; } = string.Empty;

        [Ignore]
        public string Hidden { get; set; } = string.Empty;

        [Column(Name = "Kept", Length = 30)]
        public string Visible { get; set; } = string.Empty;
    }

    public sealed class EcIntRow
    {
        public int Number { get; set; }

        public string Label { get; set; } = string.Empty;
    }

    public sealed class EcLongRow
    {
        public long Id { get; set; }
    }

    [Table("EcLegacyKey")]
    public sealed class EcLegacyKeyRow
    {
        [Column(KeyGenerator = typeof(EcOldKeys), Length = 40)]
        public string Id { get; set; } = string.Empty;
    }

    /// <summary>The keys of <see cref="EcLegacyKeyRow"/>, which carry a prefix.</summary>
    public sealed class EcOldKeys : KeyGenerator<string>
    {
        public override string NewKey(ColumnDescriptor column) => "old_" + Guid.NewGuid().ToString("N");
    }

    [Table("EcGeneratedKey")]
    public sealed class EcGeneratedKeyRow
    {
        [Column(KeySource = KeySource.Caller, KeyGenerator = typeof(GuidV7KeyGenerator))]
        public Guid Id { get; set; }
    }

    /// <summary>A class derived from <see cref="ColumnAttribute"/>: a copy would be a plain one.</summary>
    [AttributeUsage(AttributeTargets.Property)]
    public sealed class EcCustomColumnAttribute : ColumnAttribute
    {
        public EcCustomColumnAttribute()
        {
            Length = 12;
        }
    }

    [Table("EcCustomAttribute")]
    public sealed class EcCustomAttributeRow
    {
        [Column(IsKey = true)]
        public int Number { get; set; }

        [EcCustomColumn]
        public string Custom { get; set; } = string.Empty;

        public string Other { get; set; } = string.Empty;
    }

    [Table("EcReadable")]
    public sealed class EcReadableRow
    {
        [Column(IsKey = true)]
        public int Id { get; set; }

        public string Caption { get; set; } = string.Empty;

        public string Data { get; set; } = string.Empty;
    }

    [Table("EcSharedRead")]
    public sealed class EcSharedReadRow
    {
        [Column(IsKey = true)]
        public int Id { get; set; }

        public string Caption { get; set; } = string.Empty;

        public string Data { get; set; } = string.Empty;
    }

    /// <summary>Registered in the container with its start value.</summary>
    public sealed class EcCountingGenerator(long start) : KeyGenerator<long>
    {
        private long last = start;

        public override long NewKey(ColumnDescriptor column) => Interlocked.Increment(ref last);
    }

    /// <summary>A service the container holds, which <see cref="EcSeededGenerator"/> needs.</summary>
    public sealed record EcSeed(long Value);

    /// <summary>Not registered itself: made from the container, which holds its seed.</summary>
    public sealed class EcSeededGenerator(EcSeed seed) : KeyGenerator<long>
    {
        private long last = seed.Value;

        public override long NewKey(ColumnDescriptor column) => Interlocked.Increment(ref last);
    }
}
