using System.Reflection;
using System.Runtime.ExceptionServices;
using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;
using cl2j.Database.SqlServer;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     The <see cref="ColumnAttribute"/> of a described column is shared by every statement of the
    ///     database, so it cannot be written to: a C# attribute needs public setters for its named
    ///     arguments, and a descriptor keeps its attribute frozen. An attribute read from a property
    ///     by reflection is a new object each time and stays writable. See issue #231.
    /// </summary>
    public class FrozenColumnAttributeTests
    {
        //Every setting of the attribute; TypeId, of Attribute, is read-only.
        private static readonly PropertyInfo[] Settings = typeof(ColumnAttribute)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanWrite)
            .ToArray();

        public static TheoryData<string> SettingNames()
        {
            var names = new TheoryData<string>();
            foreach (var setting in Settings)
                names.Add(setting.Name);
            return names;
        }

        private static void Write(ColumnAttribute attribute, string name)
        {
            var setting = Settings.Single(s => s.Name == name);
            try
            {
                setting.SetValue(attribute, setting.PropertyType.IsValueType ? Activator.CreateInstance(setting.PropertyType) : null);
            }
            catch (TargetInvocationException exception)
            {
                ExceptionDispatchInfo.Capture(exception.InnerException!).Throw();
            }
        }

        //One database without conventions and one with them and with code: the attribute of a column
        //is the one of its property, the shared default, a copy made by the code, a copy made by a
        //convention or the rewritten attribute of a key by convention.
        private static List<ColumnDescriptor> DescribedColumns()
        {
            var plain = TableDescriptorFactory.Create(typeof(FrozenRow), TestProviders.SqlServerBuilder().DatabaseFormatter);

            var services = new ServiceCollection();
            services.AddSqlServerDatabase(o => o.ConnectionString = "Server=localhost;Database=Test")
                .Conventions(c => c.DefaultStringLength(80).ColumnName(p => "c_" + p.Name))
                .Entity<FrozenRow>(e => e.Column(x => x.Coded).Length(12).Required());
            using var provider = services.BuildServiceProvider();
            var formatter = ((BaseDatabase)provider.GetRequiredService<IDatabase>()).CommandBuilder.DatabaseFormatter;
            var configured = TableDescriptorFactory.Create(typeof(FrozenRow), formatter);

            return plain.Columns.Concat(configured.Columns).ToList();
        }

        [Fact]
        public void The_columns_described_cover_every_way_an_attribute_is_made()
        {
            var columns = DescribedColumns();

            Assert.Equal(2 * typeof(FrozenRow).GetProperties().Length, columns.Count);
            Assert.Contains(columns, c => c.ColumnAttribute.Length == 40 && c.ColumnAttribute.Name == "c_Declared");
            Assert.Contains(columns, c => c.ColumnAttribute.Length == 12 && c.ColumnAttribute.Required);
            Assert.Contains(columns, c => c.ColumnAttribute.Length == 80 && c.ColumnAttribute.Name == "c_Plain");
            Assert.Contains(columns, c => c.ColumnAttribute.IsKey && c.Property.Name == "Id");
            Assert.Contains(columns, c => c.ColumnAttribute is FrozenCustomColumnAttribute);
        }

        [Theory]
        [MemberData(nameof(SettingNames))]
        public void No_setting_of_the_attribute_of_a_described_column_can_be_written(string name)
        {
            foreach (var column in DescribedColumns())
            {
                var exception = Assert.Throws<InvalidOperationException>(() => Write(column.ColumnAttribute, name));
                Assert.Contains(name, exception.Message, StringComparison.Ordinal);
            }
        }

        [Theory]
        [MemberData(nameof(SettingNames))]
        public void No_setting_of_the_attribute_a_hook_receives_can_be_written(string name)
        {
            foreach (var column in DescribedColumns())
                Assert.Throws<InvalidOperationException>(() => Write(column.ResolvedAttribute, name));
        }

        [Fact]
        public void The_shared_default_attribute_is_frozen_too()
        {
            var plain = TableDescriptorFactory.Create(typeof(FrozenRow), TestProviders.SqlServerBuilder().DatabaseFormatter);
            var column = plain.Columns.Single(c => c.Property.Name == nameof(FrozenRow.Plain));

            Assert.Throws<InvalidOperationException>(() => column.ColumnAttribute.Name = "Other");
            Assert.Equal(string.Empty, column.ColumnAttribute.Name);
        }

        [Fact]
        public void A_frozen_attribute_still_reads_what_it_was_given()
        {
            var plain = TableDescriptorFactory.Create(typeof(FrozenRow), TestProviders.SqlServerBuilder().DatabaseFormatter);
            var declared = plain.Columns.Single(c => c.Property.Name == nameof(FrozenRow.Declared));

            Assert.Equal(40, declared.ColumnAttribute.Length);
            Assert.Equal(40, declared.Length);
            Assert.Equal("Declared", declared.Name);
        }

        [Fact]
        public void An_attribute_read_from_a_property_is_a_new_object_that_stays_writable()
        {
            var property = typeof(FrozenRow).GetProperty(nameof(FrozenRow.Declared))!;
            TableDescriptorFactory.Create(typeof(FrozenRow), TestProviders.SqlServerBuilder().DatabaseFormatter);

            var read = property.GetCustomAttribute<ColumnAttribute>()!;
            read.Length = 99;

            Assert.Equal(99, read.Length);
            Assert.Equal(40, property.GetCustomAttribute<ColumnAttribute>()!.Length);
            Assert.Equal(40, new ColumnAttribute { Length = 40 }.Length);
        }

        //A derived builder that writes to the attribute of the column it is handed.
        private sealed class OverwritingBuilder : TestProviderCommandBuilder
        {
            public int Refused { get; private set; }

            public override TextStatement GetCreateTableStatement(TableDescriptor table)
            {
                foreach (var column in table.Columns)
                {
                    try
                    {
                        column.ColumnAttribute.Length = 10;
                    }
                    catch (InvalidOperationException)
                    {
                        Refused++;
                    }
                }

                return base.GetCreateTableStatement(table);
            }
        }

        [Fact]
        public void A_builder_that_writes_to_the_attribute_it_receives_changes_no_later_statement()
        {
            var builder = new OverwritingBuilder();
            var before = builder.InsertStatement(typeof(Parcel)).Text;

            var created = builder.CreateTableStatement(typeof(Parcel)).Text;

            Assert.Equal(typeof(Parcel).GetProperties().Length, builder.Refused);
            Assert.Equal(before, builder.InsertStatement(typeof(Parcel)).Text);
            Assert.Equal(created, builder.CreateTableStatement(typeof(Parcel)).Text);
            Assert.Contains("VARCHAR(50)", created, StringComparison.Ordinal);
            Assert.Equal(50, TableDescriptorFactory.Create(typeof(Parcel), builder.DatabaseFormatter).Columns.Single(c => c.Name == nameof(Parcel.Label)).ColumnAttribute.Length);
        }

        public sealed class FrozenCustomColumnAttribute : ColumnAttribute
        {
            public FrozenCustomColumnAttribute() => Length = 7;
        }

        public sealed class FrozenRow
        {
            public int Id { get; set; }

            [Column(Length = 40)]
            public string Declared { get; set; } = "";

            public string Plain { get; set; } = "";

            public string Coded { get; set; } = "";

            [Column(Json = true)]
            public Dictionary<string, string> Payload { get; set; } = [];

            [FrozenCustomColumn]
            public string Custom { get; set; } = "";
        }
    }
}
