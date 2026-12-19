using System.Data;
using System.Data.Common;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Configuration;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;
using cl2j.Database.Exceptions;
using cl2j.Database.Helpers;
using cl2j.Database.MySql;
using cl2j.Database.PostgreSql;
using cl2j.Database.SqlServer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using cl2j.Database.Keys;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     Rules that apply to every class of one database: <c>Conventions</c>. A name a convention
    ///     gives behaves as the same name given by an attribute; code wins over an attribute, which
    ///     wins over a convention, which wins over the default.
    /// </summary>
    public class ConventionsTests
    {
        private const string ConnectionString = "Server=localhost;Database=Test";

        private static void SnakeCase(ConventionsBuilder conventions)
            => conventions
                .ColumnName(p => NamingConventions.SnakeCase(p.Name))
                .TableName(t => NamingConventions.SnakeCase(t.Name));

        private static ServiceProvider Container(Action<IDatabaseBuilder> configure)
        {
            var services = new ServiceCollection();
            configure(services.AddSqlServerDatabase(o => o.ConnectionString = ConnectionString));
            return services.BuildServiceProvider();
        }

        private static ICommandBuilder Builder(Action<IDatabaseBuilder> configure)
            => Container(configure).GetRequiredService<ICommandBuilder>();

        private static TableDescriptor Describe<T>(Action<IDatabaseBuilder> configure)
            => TableDescriptorFactory.Create(typeof(T), Builder(configure).DatabaseFormatter);

        private static TableDescriptor Snake<T>() => Describe<T>(b => b.Conventions(SnakeCase));

        private static ColumnDescriptor Column(TableDescriptor table, string property)
            => table.Columns.Single(c => c.Property.Name == property);

        private static string[] ColumnNames(TableDescriptor table) => [.. table.Columns.Select(c => c.Name)];

        #region Names

        [Fact]
        public void A_naming_convention_names_the_table_the_columns_and_their_parameters()
        {
            var builder = Builder(b => b.Conventions(SnakeCase));

            var table = TableDescriptorFactory.Create(typeof(CvOrderLine), builder.DatabaseFormatter);

            Assert.Equal("cv_order_line", table.Name);
            Assert.Equal("[cv_order_line]", table.NameFormatted);
            Assert.Null(table.Schema);
            Assert.Equal(["id", "customer_id", "unit_label"], ColumnNames(table));
            Assert.Equal("[customer_id]", Column(table, nameof(CvOrderLine.CustomerId)).NameFormatted);
            Assert.Equal("customer_id", Column(table, nameof(CvOrderLine.CustomerId)).ParameterName);
            //A type hook that reads the attribute sees the name, as one given by [Column(Name)].
            Assert.Equal("customer_id", Column(table, nameof(CvOrderLine.CustomerId)).ColumnAttribute.Name);
            Assert.StartsWith("INSERT INTO [cv_order_line] ([customer_id],[unit_label]) VALUES (@customer_id,@unit_label)",
                builder.InsertStatement(typeof(CvOrderLine)).Text, StringComparison.Ordinal);
        }

        [Fact]
        public void A_name_an_attribute_gives_wins_over_the_convention()
        {
            var table = Snake<CvNamedRow>();

            Assert.Equal("Legacy_Rows", table.Name);
            Assert.Equal("legacy", table.Schema);
            Assert.Equal(["id", "Cust", "other_value"], ColumnNames(table));
        }

        [Fact]
        public void A_name_given_in_code_wins_over_the_convention()
        {
            var table = Describe<CvOrderLine>(b => b.Conventions(SnakeCase).Entity<CvOrderLine>(e =>
            {
                e.Table("Lines");
                e.Column(o => o.CustomerId).Name("Client");
            }));

            Assert.Equal("Lines", table.Name);
            Assert.Equal(["id", "Client", "unit_label"], ColumnNames(table));
        }

        [Fact]
        public void A_table_given_by_MapTable_wins_over_the_convention()
        {
            var table = Describe<CvOrderLine>(b => b.MapTable<CvOrderLine>("Mapped").Conventions(SnakeCase));

            Assert.Equal("Mapped", table.Name);
            Assert.Equal("customer_id", table.Columns[1].Name);
        }

        [Fact]
        public void The_table_convention_is_not_asked_about_a_table_already_named()
        {
            var asked = new List<Type>();
            var builder = Builder(b => b
                .MapTable<CvOrderLine>("Mapped")
                .Entity<CvOtherRow>(e => e.Table("Coded"))
                .Conventions(c => c.TableName(t =>
                {
                    asked.Add(t);
                    return t.Name;
                })));

            TableDescriptorFactory.Create(typeof(CvOrderLine), builder.DatabaseFormatter);
            TableDescriptorFactory.Create(typeof(CvOtherRow), builder.DatabaseFormatter);
            TableDescriptorFactory.Create(typeof(CvNamedRow), builder.DatabaseFormatter);

            Assert.Empty(asked);
        }

        [Fact]
        public void A_filter_object_names_its_columns_by_the_convention_and_is_never_taken_for_a_table()
        {
            var asked = new List<Type>();
            var builder = Builder(b => b.Conventions(c => c
                .ColumnName(p => NamingConventions.SnakeCase(p.Name))
                .TableName(t =>
                {
                    asked.Add(t);
                    return NamingConventions.SnakeCase(t.Name);
                })));
            var filter = new { CustomerId = 1 };

            var statement = builder.QueryStatement(typeof(CvOrderLine), filter.GetType());

            Assert.Equal("SELECT [id],[customer_id],[unit_label] FROM [cv_order_line] WHERE [customer_id]=@customer_id", statement.Text);
            Assert.Equal([typeof(CvOrderLine)], asked);
        }

        [Fact]
        public void Each_setting_of_several_calls_is_kept_and_the_last_one_wins()
        {
            var table = Describe<CvOrderLine>(b => b
                .Conventions(c => c.TableName(_ => "first").ColumnName(p => p.Name.ToUpperInvariant()))
                .Conventions(c => c.TableName(t => t.Name + "s")));

            Assert.Equal("CvOrderLines", table.Name);
            Assert.Equal(["ID", "CUSTOMERID", "UNITLABEL"], ColumnNames(table));
        }

        [Fact]
        public void A_database_without_conventions_keeps_the_names_of_its_types()
        {
            var services = new ServiceCollection();
            services.AddSqlServerDatabase(o => o.ConnectionString = ConnectionString);
            services.AddSqlServerDatabase("snake", o => o.ConnectionString = ConnectionString).Conventions(SnakeCase);
            services.AddSqlServerDatabase("plain", o => o.ConnectionString = ConnectionString);
            using var provider = services.BuildServiceProvider();

            TableDescriptor Of(ICommandBuilder builder) => TableDescriptorFactory.Create(typeof(CvOrderLine), builder.DatabaseFormatter);

            Assert.Equal("cv_order_line", Of(provider.GetRequiredKeyedService<ICommandBuilder>("snake")).Name);
            Assert.Equal("CvOrderLine", Of(provider.GetRequiredKeyedService<ICommandBuilder>("plain")).Name);
            Assert.Equal(["Id", "CustomerId", "UnitLabel"], ColumnNames(Of(provider.GetRequiredService<ICommandBuilder>())));
        }

        [Fact]
        public void The_conventions_of_the_default_database_do_not_reach_a_named_one()
        {
            var services = new ServiceCollection();
            services.AddSqlServerDatabase(o => o.ConnectionString = ConnectionString).Conventions(SnakeCase);
            services.AddSqlServerDatabase("plain", o => o.ConnectionString = ConnectionString);
            using var provider = services.BuildServiceProvider();

            var table = TableDescriptorFactory.Create(typeof(CvOrderLine), provider.GetRequiredKeyedService<ICommandBuilder>("plain").DatabaseFormatter);

            Assert.Equal("CvOrderLine", table.Name);
        }

        [Fact]
        public void The_Id_rule_reads_the_name_before_any_convention()
        {
            var table = Snake<CvOrderLine>();

            var key = Assert.Single(table.Keys);
            Assert.Equal("id", key.Name);
            Assert.Equal(Keys.KeySource.Server, key.KeySource);
        }

        [Fact]
        public void A_foreign_key_is_written_as_given_in_the_table_a_convention_names()
        {
            var builder = Builder(b => b.Conventions(SnakeCase));

            var ddl = ((SqlServerCommandBuilder)builder).CreateTableStatement(typeof(CvChildRow)).Text;

            Assert.Contains("CONSTRAINT [FK_Child_Parent] FOREIGN KEY ([parent_id]) REFERENCES [CvParents]([ParentKey])", ddl, StringComparison.Ordinal);
        }

        [Fact]
        public void A_foreign_key_is_renamed_in_a_table_mapped_away_from_the_one_the_convention_names()
        {
            var builder = Builder(b => b.MapTable<CvChildRow>("elsewhere").Conventions(SnakeCase));

            var ddl = ((SqlServerCommandBuilder)builder).CreateTableStatement(typeof(CvChildRow)).Text;

            Assert.Contains("CONSTRAINT [FK_Child_Parent_", ddl, StringComparison.Ordinal);
        }

        #endregion

        #region Readers

        private static DataTableReader Rows(string captionColumn, string caption)
        {
            var table = new DataTable();
            table.Columns.Add("Id", typeof(int));
            table.Columns.Add(captionColumn, typeof(string));
            table.Rows.Add(1, caption);
            var reader = table.CreateDataReader();
            reader.Read();
            return reader;
        }

        [Fact]
        public void A_type_whose_column_names_a_convention_changes_is_read_by_the_run_time_reader()
        {
            //The plain database is read first: its reader is the generated one, kept for the type.
            var plain = Describe<CvReadRow>(_ => { });
            var renamed = Describe<CvReadRow>(b => b.Conventions(c => c.ColumnName(p => p.Name == "Caption" ? "Title" : p.Name)));

            var plainReader = DbReaderExtensions.GetRowReader<CvReadRow>(plain);
            var renamedReader = DbReaderExtensions.GetRowReader<CvReadRow>(renamed);

            Assert.True(plainReader.IsGenerated);
            Assert.False(renamedReader.IsGenerated);
            var data = Rows("Title", "caption");
            Assert.Equal("caption", renamedReader.Read(data, renamedReader.GetOrdinals(data)).Caption);
        }

        [Fact]
        public void A_type_only_the_table_of_which_a_convention_changes_keeps_its_generated_reader()
        {
            var table = Describe<CvTableOnlyRow>(b => b.Conventions(c => c
                .TableName(t => "tbl_" + t.Name)
                .ColumnName(p => p.Name)));

            Assert.True(DbReaderExtensions.GetRowReader<CvTableOnlyRow>(table).IsGenerated);
        }

        #endregion

        #region Keys

        private static void CodeKey(ConventionsBuilder conventions) => conventions.Key(p => p.Name == "Code");

        [Fact]
        public void The_key_convention_makes_the_key_of_a_type_that_declares_none()
        {
            var byString = Assert.Single(Describe<CvCodeRow>(b => b.Conventions(CodeKey)).Keys);
            var byInt = Assert.Single(Describe<CvNumberedRow>(b => b.Conventions(CodeKey)).Keys);

            Assert.Equal("Code", byString.Name);
            Assert.Equal(Keys.KeySource.Caller, byString.KeySource);
            Assert.Equal(Keys.KeySource.Server, byInt.KeySource);
            Assert.True(byString.IsKey);
        }

        [Fact]
        public void Several_matches_make_a_composite_key_in_declaration_order()
        {
            var table = Describe<CvPairRow>(b => b.Conventions(c => c.Key(p => p.Name.EndsWith("Id", StringComparison.Ordinal))));

            Assert.Equal(["OrderId", "LineId"], table.Keys.Select(k => k.Name));
            Assert.All(table.Keys, k => Assert.True(k.IsPartOfCompositeKey));
            Assert.All(table.Keys, k => Assert.Equal(Keys.KeySource.Caller, k.KeySource));
        }

        [Fact]
        public void The_key_convention_replaces_the_Id_rule()
        {
            var table = Describe<CvCodeRow>(b => b.Conventions(c => c.Key(_ => false)));

            Assert.Empty(table.Keys);
            Assert.False(Column(table, "Id").IsKey);
        }

        [Fact]
        public void A_declared_key_wins_and_the_convention_is_not_asked()
        {
            var asked = new List<string>();
            var builder = Builder(b => b
                .Entity<CvCodeRow>(e => e.Key(o => o.Id))
                .Conventions(c => c.Key(p =>
                {
                    asked.Add(p.Name);
                    return true;
                })));

            var inCode = TableDescriptorFactory.Create(typeof(CvCodeRow), builder.DatabaseFormatter);
            var byAttribute = TableDescriptorFactory.Create(typeof(CvDeclaredKeyRow), builder.DatabaseFormatter);

            Assert.Equal("Id", Assert.Single(inCode.Keys).Name);
            Assert.Equal("Number", Assert.Single(byAttribute.Keys).Name);
            Assert.Empty(asked);
        }

        [Fact]
        public void The_key_convention_sees_only_the_mapped_properties_of_an_entity()
        {
            var asked = new List<string>();
            var builder = Builder(b => b.Conventions(c => c.Key(p =>
            {
                asked.Add(p.Name);
                return false;
            })));
            var filter = new { Code = "x" };

            builder.QueryStatement(typeof(CvIgnoredRow), filter.GetType());

            Assert.Equal(["Id"], asked);
        }

        [Fact]
        public void A_key_convention_reads_the_property_and_not_the_column_name()
        {
            var table = Describe<CvNumberedRow>(b => b.Conventions(c =>
            {
                SnakeCase(c);
                CodeKey(c);
            }));

            Assert.Equal("code", Assert.Single(table.Keys).Name);
        }

        [Fact]
        public void A_key_convention_that_throws_is_the_inner_exception()
        {
            var failure = new KeyNotFoundException("no key rule for it");

            var exception = Assert.Throws<DatabaseException>(() => Describe<CvCodeRow>(b => b.Conventions(c => c.Key(_ => throw failure))));

            Assert.Contains("CvCodeRow.Id", exception.Message, StringComparison.Ordinal);
            Assert.Same(failure, exception.InnerException);
        }

        [Fact]
        public void A_key_convention_that_changes_the_keys_does_not_share_the_reader_of_the_type()
        {
            //Read first on the database that does not make Id the key: its Id may be NULL, which a
            //key is not checked for.
            var unkeyed = Describe<CvKeyReadRow>(b => b.Conventions(c => c.Key(_ => false)));
            var plain = Describe<CvKeyReadRow>(_ => { });

            var unkeyedReader = DbReaderExtensions.GetRowReader<CvKeyReadRow>(unkeyed);
            var plainReader = DbReaderExtensions.GetRowReader<CvKeyReadRow>(plain);

            Assert.False(unkeyedReader.IsGenerated);
            Assert.True(plainReader.IsGenerated);
        }

        [Fact]
        public void A_key_convention_that_agrees_with_the_Id_rule_keeps_the_generated_reader()
        {
            var table = Describe<CvSameKeyReadRow>(b => b.Conventions(c => c.Key(p => p.Name == "Id")));

            Assert.True(DbReaderExtensions.GetRowReader<CvSameKeyReadRow>(table).IsGenerated);
        }

        [Fact]
        public void GetKeys_on_a_list_of_columns_still_takes_the_column_named_Id()
        {
            List<ColumnDescriptor> columns =
            [
                new() { Name = "Code", ColumnAttribute = new ColumnAttribute() },
                new() { Name = "Id", ColumnAttribute = new ColumnAttribute() }
            ];

            var key = Assert.Single(columns.GetKeys());

            Assert.Same(columns[1], key);
            Assert.True(key.IsKey);
        }

        #endregion

        #region String length

        [Fact]
        public void The_default_length_is_the_length_of_a_string_that_declares_none()
        {
            var table = Describe<CvTextRow>(b => b
                .AddTypeHandler<CvCode, string>(c => c.Value, v => new CvCode(v))
                .AddTypeHandler<CvNumber, int>(c => c.Value, v => new CvNumber(v))
                .Conventions(c => c.DefaultStringLength(80)));

            Assert.Equal(80, Column(table, nameof(CvTextRow.Plain)).Length);
            Assert.Equal(80, Column(table, nameof(CvTextRow.Plain)).ColumnAttribute.Length);
            Assert.Equal(80, Column(table, nameof(CvTextRow.Handled)).Length);
            Assert.Equal(12, Column(table, nameof(CvTextRow.Sized)).Length);
            Assert.Equal(0, Column(table, nameof(CvTextRow.Typed)).Length);
            Assert.Equal(0, Column(table, nameof(CvTextRow.Document)).Length);
            Assert.Equal(0, Column(table, nameof(CvTextRow.Number)).Length);
            Assert.Equal(0, Column(table, nameof(CvTextRow.Amount)).Length);
            Assert.Equal(0, Column(table, nameof(CvTextRow.Id)).Length);
        }

        [Fact]
        public void A_length_of_none_given_in_code_wins_over_the_default_length()
        {
            //ColumnBuilder.Length: 0 is "none", over an attribute that gives one too.
            var table = Describe<CvTextRow>(b => b
                .AddTypeHandler<CvCode, string>(c => c.Value, v => new CvCode(v))
                .AddTypeHandler<CvNumber, int>(c => c.Value, v => new CvNumber(v))
                .Entity<CvTextRow>(e =>
                {
                    e.Column(o => o.Plain).Length(0);
                    e.Column(o => o.Sized).Length(0);
                })
                .Conventions(c => c.DefaultStringLength(80)));

            Assert.Equal(0, Column(table, nameof(CvTextRow.Plain)).Length);
            Assert.Equal(0, Column(table, nameof(CvTextRow.Sized)).Length);
            Assert.Equal(80, Column(table, nameof(CvTextRow.Handled)).Length);
        }

        [Fact]
        public void Without_the_convention_a_string_keeps_no_length()
        {
            var table = Describe<CvTableOnlyRow>(b => b.Conventions(c => c.TableName(t => t.Name)));

            Assert.Equal(0, Column(Describe<CvTextRow>(b => b.Conventions(SnakeCase)), nameof(CvTextRow.Plain)).Length);
            Assert.Equal(50, Column(table, nameof(CvTableOnlyRow.Caption)).Length);
        }

        [Theory]
        [InlineData("SqlServer", "varchar(80)")]
        [InlineData("MySql", "varchar(80)")]
        [InlineData("PostgreSql", "varchar(80)")]
        public void The_default_length_is_written_in_the_create_table_of_each_provider(string provider, string type)
        {
            var services = new ServiceCollection();
            var database = provider switch
            {
                "SqlServer" => services.AddSqlServerDatabase(o => o.ConnectionString = ConnectionString),
                "MySql" => services.AddMySqlDatabase(o => o.ConnectionString = ConnectionString),
                _ => services.AddPostgreSqlDatabase(o => o.ConnectionString = ConnectionString)
            };
            database.Conventions(c => c.DefaultStringLength(80));
            using var container = services.BuildServiceProvider();

            //A string key is refused without a length: the convention gives it one.
            var ddl = container.GetRequiredService<ICommandBuilder>().CreateTableStatement(typeof(CvStringKeyRow)).Text;

            Assert.Equal(2, ddl.Split(type, StringSplitOptions.None).Length - 1);
        }

        [Fact]
        public void A_length_alone_keeps_the_generated_reader()
        {
            var table = Describe<CvSizedReadRow>(b => b.Conventions(c => c.DefaultStringLength(80)));

            Assert.Equal(80, Column(table, nameof(CvSizedReadRow.Name)).Length);
            Assert.True(DbReaderExtensions.GetRowReader<CvSizedReadRow>(table).IsGenerated);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        public void A_default_length_below_one_is_refused(int length)
        {
            var builder = new ServiceCollection().AddSqlServerDatabase(o => o.ConnectionString = ConnectionString);

            Assert.Throws<ArgumentOutOfRangeException>(() => builder.Conventions(c => c.DefaultStringLength(length)));
        }

        #endregion

        #region Parameters of raw SQL and of filters

        //A database over a connection that records its commands.
        private sealed class CvDatabase(ICommandBuilder commandBuilder) : BaseDatabase(commandBuilder, new DatabaseOptions(), NullLogger.Instance)
        {
            public RecordingDbConnection Connection { get; } = new();

            protected override Task<DbConnection> CreateConnection()
            {
                Connection.Open();
                return Task.FromResult<DbConnection>(Connection);
            }
        }

        private static string[] BoundNames(CvDatabase database)
            => [.. database.Connection.Commands[^1].Parameters.Cast<DbParameter>().Select(p => p.ParameterName)];

        [Fact]
        public async Task Raw_sql_binds_a_parameter_object_under_its_property_names()
        {
            var database = new CvDatabase(Builder(b => b.Conventions(SnakeCase)));

            await database.Execute("UPDATE [cv_order_line] SET [unit_label]=@UnitLabel WHERE [customer_id]=@CustomerId", new { CustomerId = 1, UnitLabel = "box" }, TestContext.Current.CancellationToken);
            Assert.Equal(["CustomerId", "UnitLabel"], BoundNames(database));

            await database.Query<CvOrderLine>("SELECT * FROM [cv_order_line] WHERE [customer_id]=@CustomerId", new { CustomerId = 1 }, TestContext.Current.CancellationToken);
            Assert.Equal(["CustomerId"], BoundNames(database));
        }

        [Fact]
        public async Task Raw_sql_binds_a_name_given_by_an_attribute_or_in_code_under_that_name()
        {
            var database = new CvDatabase(Builder(b => b.Conventions(SnakeCase)
                .Entity<CvOrderLine>(e => e.Column(o => o.CustomerId).Name("Client"))));

            await database.Execute("DELETE FROM t WHERE a=@Cust", new CvNamedRow { CustomerId = 1 }, TestContext.Current.CancellationToken);
            Assert.Equal(["Id", "Cust", "OtherValue"], BoundNames(database));

            await database.Execute("DELETE FROM t WHERE a=@Client", new CvOrderLine { CustomerId = 1 }, TestContext.Current.CancellationToken);
            Assert.Equal(["Id", "Client", "UnitLabel"], BoundNames(database));
        }

        [Fact]
        public async Task A_filter_the_library_writes_binds_under_the_names_of_its_columns()
        {
            var database = new CvDatabase(Builder(b => b.Conventions(SnakeCase)));

            await database.Table<CvOrderLine>().QuerySingle(new { CustomerId = 1 }, TestContext.Current.CancellationToken);

            Assert.EndsWith("WHERE [customer_id]=@customer_id", database.Connection.Commands[^1].CommandText, StringComparison.Ordinal);
            Assert.Equal(["customer_id"], BoundNames(database));
        }

        #endregion

        #region Errors

        [Fact]
        public void A_null_argument_is_refused()
        {
            var builder = new ServiceCollection().AddSqlServerDatabase(o => o.ConnectionString = ConnectionString);

            Assert.Throws<ArgumentNullException>(() => DatabaseExtensions.Conventions(null!, _ => { }));
            Assert.Throws<ArgumentNullException>(() => builder.Conventions(null!));
            builder.Conventions(c =>
            {
                Assert.Throws<ArgumentNullException>(() => c.TableName(null!));
                Assert.Throws<ArgumentNullException>(() => c.ColumnName(null!));
            });
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("  ")]
        public void A_convention_that_gives_no_table_name_names_the_type(string? name)
        {
            var exception = Assert.Throws<DatabaseException>(() => Describe<CvOrderLine>(b => b.Conventions(c => c.TableName(_ => name!))));

            Assert.Contains(nameof(CvOrderLine), exception.Message, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("  ")]
        public void A_convention_that_gives_no_column_name_names_the_property(string? name)
        {
            var exception = Assert.Throws<DatabaseException>(() => Describe<CvOrderLine>(b => b.Conventions(c => c.ColumnName(_ => name!))));

            Assert.Contains("CvOrderLine.Id", exception.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void A_table_convention_that_throws_is_the_inner_exception()
        {
            var failure = new KeyNotFoundException("no table for it");

            var exception = Assert.Throws<DatabaseException>(() => Describe<CvOrderLine>(b => b.Conventions(c => c.TableName(_ => throw failure))));

            Assert.Contains(nameof(CvOrderLine), exception.Message, StringComparison.Ordinal);
            Assert.Same(failure, exception.InnerException);
        }

        [Fact]
        public void A_column_convention_that_throws_is_the_inner_exception()
        {
            var failure = new KeyNotFoundException("no column for it");

            var exception = Assert.Throws<DatabaseException>(() => Describe<CvOrderLine>(b => b.Conventions(c => c.ColumnName(_ => throw failure))));

            Assert.Contains("CvOrderLine.Id", exception.Message, StringComparison.Ordinal);
            Assert.Same(failure, exception.InnerException);
        }

        [Fact]
        public async Task A_configured_type_with_a_failing_convention_stops_the_host_at_start()
        {
            var builder = Host.CreateApplicationBuilder();
            builder.Services.AddSqlServerDatabase(o => o.ConnectionString = ConnectionString)
                .Entity<CvOrderLine>(e => e.Table("Lines"))
                .Conventions(c => c.ColumnName(_ => null!));
            using var host = builder.Build();

            var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync(TestContext.Current.CancellationToken));

            Assert.Contains("CvOrderLine.Id", exception.Message, StringComparison.Ordinal);
        }

        #endregion
    }

    public class CvOrderLine
    {
        public int Id { get; set; }
        public int CustomerId { get; set; }
        public string? UnitLabel { get; set; }
    }

    public class CvOtherRow
    {
        public int Id { get; set; }
    }

    [Table("Legacy_Rows", Schema = "legacy")]
    public class CvNamedRow
    {
        public int Id { get; set; }

        [Column(Name = "Cust")]
        public int CustomerId { get; set; }

        public int OtherValue { get; set; }
    }

    public class CvChildRow
    {
        public int Id { get; set; }

        [ForeignKey("FK_Child_Parent", "CvParents", "ParentKey")]
        public int ParentId { get; set; }
    }

    //[Column] is what makes the source generator write a reader for a type.
    public sealed class CvReadRow
    {
        public int Id { get; set; }

        [Column(Length = 50)]
        public string Caption { get; set; } = string.Empty;
    }

    public sealed class CvTableOnlyRow
    {
        public int Id { get; set; }

        [Column(Length = 50)]
        public string Caption { get; set; } = string.Empty;
    }

    public class CvCodeRow
    {
        public int Id { get; set; }
        public string Code { get; set; } = string.Empty;
    }

    public class CvNumberedRow
    {
        public int Code { get; set; }
        public string? Label { get; set; }
    }

    public class CvPairRow
    {
        public int OrderId { get; set; }
        public int LineId { get; set; }
        public int Quantity { get; set; }
    }

    public class CvDeclaredKeyRow
    {
        public int Id { get; set; }

        [Column(IsKey = true)]
        public int Number { get; set; }
    }

    public class CvIgnoredRow
    {
        public int Id { get; set; }

        [Ignore]
        public string? Code { get; set; }
    }

    public sealed class CvKeyReadRow
    {
        public int Id { get; set; }

        [Column(Length = 50)]
        public string Caption { get; set; } = string.Empty;
    }

    public sealed class CvSameKeyReadRow
    {
        public int Id { get; set; }

        [Column(Length = 50)]
        public string Caption { get; set; } = string.Empty;
    }

    public sealed class CvSizedReadRow
    {
        public int Id { get; set; }

        [Column(Required = true)]
        public string Name { get; set; } = string.Empty;
    }

    public readonly record struct CvCode(string Value);

    public readonly record struct CvNumber(int Value);

    public class CvTextRow
    {
        public int Id { get; set; }
        public string? Plain { get; set; }
        public CvCode Handled { get; set; }

        [Column(Length = 12)]
        public string? Sized { get; set; }

        [Column(TypeName = "text")]
        public string? Typed { get; set; }

        [Column(Json = true)]
        public List<string>? Document { get; set; }

        public CvNumber Number { get; set; }
        public decimal Amount { get; set; }
    }

    public class CvStringKeyRow
    {
        public string Id { get; set; } = string.Empty;
        public string? Label { get; set; }
    }
}
