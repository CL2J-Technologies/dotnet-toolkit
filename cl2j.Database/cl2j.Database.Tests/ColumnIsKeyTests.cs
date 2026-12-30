using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;
using cl2j.Database.Keys;
using cl2j.Database.SqlServer;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     <c>[Column(IsKey = true)]</c> says a column is a key and nothing about who supplies its
    ///     value: the source follows from the type of the key, as it does for any key that declares
    ///     none.
    /// </summary>
    public class ColumnIsKeyTests
    {
        private static TableDescriptor Describe(Type type)
            => TableDescriptorFactory.Create(type, TestProviders.SqlServerBuilder().DatabaseFormatter);

        [Theory]
        [InlineData(typeof(IntKeyed), KeySource.Server)]
        [InlineData(typeof(LongKeyed), KeySource.Server)]
        [InlineData(typeof(GuidKeyed), KeySource.Server)]
        [InlineData(typeof(StringKeyed), KeySource.Caller)]
        public void A_column_declared_a_key_takes_the_source_of_its_type(Type type, KeySource source)
        {
            var column = Describe(type).Columns.Single(c => c.Property.Name == "Code");

            Assert.True(column.IsKey);
            Assert.Equal(source, column.KeySource);
            Assert.Null(column.KeyGenerator);
            //Id is not a key by convention: the table declares one.
            Assert.False(Describe(type).Columns.Single(c => c.Property.Name == "Id").IsKey);
            Assert.Contains("Key=Key", column.ToString(), StringComparison.Ordinal);
        }

        [Fact]
        public void Two_columns_declared_keys_make_a_composite_key_the_caller_supplies()
        {
            var table = Describe(typeof(CompositeKeyed));

            Assert.Equal(["First", "Second"], table.Keys.Select(k => k.Name));
            Assert.All(table.Keys, key => Assert.Equal(KeySource.Caller, key.KeySource));
            Assert.All(table.Keys, key => Assert.True(key.IsPartOfCompositeKey));
        }

        [Fact]
        public void A_source_declared_beside_IsKey_is_the_one_taken()
        {
            var column = Describe(typeof(CallerKeyed)).Columns.Single(c => c.Name == "Id");

            Assert.True(column.IsKey);
            Assert.Equal(KeySource.Caller, column.KeySource);
        }

        [Fact]
        public void A_hook_given_the_settings_of_the_column_sees_that_it_is_a_key()
        {
            var column = Describe(typeof(StringKeyed)).Columns.Single(c => c.Name == "Code");

            Assert.True(column.ResolvedAttribute.IsKey);
            Assert.False(Describe(typeof(StringKeyed)).Columns.Single(c => c.Name == "Id").ResolvedAttribute.IsKey);
        }

        [Fact]
        public void A_key_by_convention_is_declared_a_key_on_its_attribute()
        {
            var column = Describe(typeof(ConventionKeyed)).Columns.Single(c => c.Name == "Id");

            Assert.True(column.ColumnAttribute.IsKey);
        }

        [Fact]
        public void A_key_stays_one_when_a_convention_and_code_complete_the_column()
        {
            var services = new ServiceCollection();
            services.AddSqlServerDatabase(o => o.ConnectionString = "Server=localhost;Database=Test")
                .Conventions(c => c.DefaultStringLength(50).ColumnName(p => "c_" + p.Name))
                .Entity<StringKeyed>(e => e.Column(x => x.Code).Required())
                .Entity<Undeclared>(e => e.Key(x => x.Number));
            using var provider = services.BuildServiceProvider();
            var builder = ((BaseDatabase)provider.GetRequiredService<IDatabase>()).CommandBuilder.DatabaseFormatter;

            var declared = TableDescriptorFactory.Create(typeof(StringKeyed), builder).Columns.Single(c => c.Property.Name == "Code");
            var given = TableDescriptorFactory.Create(typeof(Undeclared), builder).Columns.Single(c => c.Property.Name == "Number");

            Assert.True(declared.IsKey);
            Assert.True(declared.ColumnAttribute.IsKey);
            Assert.Equal(50, declared.Length);
            Assert.Equal("c_Code", declared.Name);
            Assert.True(given.IsKey);
            Assert.True(given.ColumnAttribute.IsKey);
        }

        [Theory]
        [InlineData(typeof(StringKeyed))]
        [InlineData(typeof(SourceKeyed))]
        [InlineData(typeof(GeneratorKeyed))]
        [InlineData(typeof(PrefixKeyed))]
        public void A_key_declared_on_the_attribute_is_shown_and_handed_to_a_hook_as_one(Type type)
        {
            var table = Describe(type);
            var key = table.Columns.Single(c => c.Property.Name == "Code");
            var other = table.Columns.Single(c => c.Property.Name == "Id");

            Assert.Contains("Key=Key", key.ToString(), StringComparison.Ordinal);
            Assert.True(key.ResolvedAttribute.IsKey);
            Assert.Contains("Key=None", other.ToString(), StringComparison.Ordinal);
            Assert.False(other.ResolvedAttribute.IsKey);
        }

        [Fact]
        public void A_key_declared_in_code_or_by_the_key_convention_is_shown_as_one()
        {
            var services = new ServiceCollection();
            services.AddSqlServerDatabase(o => o.ConnectionString = "Server=localhost;Database=Test")
                .Conventions(c => c.Key(p => p.Name == "Number"))
                .Entity<CodeKeyed>(e => e.Key(x => x.Code));
            using var provider = services.BuildServiceProvider();
            var builder = ((BaseDatabase)provider.GetRequiredService<IDatabase>()).CommandBuilder.DatabaseFormatter;

            var given = TableDescriptorFactory.Create(typeof(CodeKeyed), builder).Columns.Single(c => c.Property.Name == "Code");
            var conventional = TableDescriptorFactory.Create(typeof(Undeclared), builder).Columns.Single(c => c.Property.Name == "Number");

            Assert.All([given, conventional], column =>
            {
                Assert.Contains("Key=Key", column.ToString(), StringComparison.Ordinal);
                Assert.True(column.ResolvedAttribute.IsKey);
            });
        }

        public sealed class SourceKeyed
        {
            public int Id { get; set; }

            [Column(KeySource = KeySource.Caller)]
            public string Code { get; set; } = "";
        }

        public sealed class GeneratorKeyed
        {
            public int Id { get; set; }

            [Column(KeyGenerator = typeof(ResolvedAttributeTests.RaKeyGenerator))]
            public string Code { get; set; } = "";
        }

        public sealed class PrefixKeyed
        {
            public int Id { get; set; }

            [Column(KeyPrefix = "pk_", Length = 40)]
            public string Code { get; set; } = "";
        }

        public sealed class CodeKeyed
        {
            public int Id { get; set; }

            public string Code { get; set; } = "";
        }

        public sealed class IntKeyed
        {
            public int Id { get; set; }

            [Column(IsKey = true)]
            public int Code { get; set; }
        }

        public sealed class LongKeyed
        {
            public int Id { get; set; }

            [Column(IsKey = true)]
            public long Code { get; set; }
        }

        public sealed class GuidKeyed
        {
            public int Id { get; set; }

            [Column(IsKey = true)]
            public Guid Code { get; set; }
        }

        public sealed class StringKeyed
        {
            public int Id { get; set; }

            [Column(IsKey = true)]
            public string Code { get; set; } = "";
        }

        public sealed class CompositeKeyed
        {
            [Column(IsKey = true)]
            public int First { get; set; }

            [Column(IsKey = true)]
            public int Second { get; set; }
        }

        public sealed class CallerKeyed
        {
            [Column(IsKey = true, KeySource = KeySource.Caller)]
            public int Id { get; set; }
        }

        public sealed class ConventionKeyed
        {
            public int Id { get; set; }
        }

        public sealed class Undeclared
        {
            public int Number { get; set; }
        }
    }
}
