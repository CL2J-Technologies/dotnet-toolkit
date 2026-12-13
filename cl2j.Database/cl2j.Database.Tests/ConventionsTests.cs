using System.Data;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Configuration;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;
using cl2j.Database.Exceptions;
using cl2j.Database.Helpers;
using cl2j.Database.SqlServer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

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
            Assert.StartsWith("INSERT INTO [cv_order_line] ([customer_id],[unit_label]) VALUES (@customer_id,@unit_label)",
                builder.GetInsertStatement(typeof(CvOrderLine)).Text, StringComparison.Ordinal);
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

            var statement = builder.GetQueryStatement(typeof(CvOrderLine), filter.GetType());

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

            var ddl = ((SqlServerCommandBuilder)builder).GetCreateTableStatement(typeof(CvChildRow)).Text;

            Assert.Contains("CONSTRAINT [FK_Child_Parent] FOREIGN KEY ([parent_id]) REFERENCES [CvParents]([ParentKey])", ddl, StringComparison.Ordinal);
        }

        [Fact]
        public void A_foreign_key_is_renamed_in_a_table_mapped_away_from_the_one_the_convention_names()
        {
            var builder = Builder(b => b.MapTable<CvChildRow>("elsewhere").Conventions(SnakeCase));

            var ddl = ((SqlServerCommandBuilder)builder).GetCreateTableStatement(typeof(CvChildRow)).Text;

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
}
