using System.Text;
using System.Text.RegularExpressions;
using cl2j.Database.Databases;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     A <c>[ForeignKey]</c> fixes the name of its constraint, and a server wants that name once
    ///     per schema. A second table made from the same type needs one of its own. See issue #152.
    /// </summary>
    public partial class TableViewDdlTests
    {
        //PostgreSQL's limit, in bytes: the shortest of the three.
        private const int LongestName = 63;

        [GeneratedRegex("CONSTRAINT `([^`]*)` FOREIGN KEY .*REFERENCES (\\S+)")]
        private static partial Regex ForeignKey();

        private static async Task<(string Name, string References)> ForeignKeyOf<T>(string? name = null, string? schema = null)
        {
            var database = new RecordingDatabase(new TestProviderCommandBuilder());
            var view = name is null ? database.Table<T>() : database.Table<T>(name, schema);

            await view.CreateTable(TestContext.Current.CancellationToken);

            var match = ForeignKey().Match(database.Connections.Single().Commands.Single().CommandText);
            Assert.True(match.Success);
            return (match.Groups[1].Value, match.Groups[2].Value);
        }

        [Theory]
        [InlineData(null, null)]
        [InlineData("ParcelNotes", null)]
        [InlineData("ParcelNotes", "archive")]
        public async Task The_declared_table_keeps_the_declared_constraint_name(string? name, string? schema)
        {
            Assert.Equal("FK_ParcelNotes_Parcels", (await ForeignKeyOf<ParcelNote>(name, schema)).Name);
        }

        [Fact]
        public async Task Another_table_gets_a_constraint_name_of_its_own()
        {
            var first = await ForeignKeyOf<ParcelNote>("ParcelNotes_2024");
            var again = await ForeignKeyOf<ParcelNote>("ParcelNotes_2024");
            var second = await ForeignKeyOf<ParcelNote>("ParcelNotes_2025");

            Assert.StartsWith("FK_ParcelNotes_Parcels_", first.Name, StringComparison.Ordinal);
            Assert.Equal(first.Name, again.Name);
            Assert.NotEqual(first.Name, second.Name);
        }

        [Fact]
        public async Task A_foreign_key_keeps_referencing_the_table_its_attribute_names()
        {
            Assert.StartsWith("`sales`.`Parcels`", (await ForeignKeyOf<ParcelNote>("ParcelNotes_2024", "archive")).References, StringComparison.Ordinal);
        }

        [Fact]
        public async Task A_derived_constraint_name_stays_within_the_shortest_limit()
        {
            var first = await ForeignKeyOf<LongNote>(new string('t', 128));
            var second = await ForeignKeyOf<LongNote>(new string('t', 127) + "u");

            Assert.True(Encoding.UTF8.GetByteCount(first.Name) <= LongestName, first.Name);
            Assert.True(Encoding.UTF8.GetByteCount(first.Name) > LongestName - 4, first.Name);
            Assert.StartsWith("FK_éé", first.Name, StringComparison.Ordinal);
            Assert.DoesNotContain('�', first.Name);
            Assert.NotEqual(first.Name, second.Name);
        }

        [Fact]
        public async Task A_mapped_table_gets_a_constraint_name_of_its_own()
        {
            var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
            services.AddDatabaseProvider(null, o => o.ConnectionString = "recording", () => new TestProviderCommandBuilder(), (o, b, l) => new RecordingDatabase(b, o, l))
                .MapTable<ParcelNote>("ParcelNotes_eu");
            using var provider = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services);
            var database = (RecordingDatabase)provider.GetService(typeof(IDatabase))!;
            var connection = database.Open();
            var session = database.Use(connection);

            await session.Table<ParcelNote>().CreateTable(TestContext.Current.CancellationToken);

            var match = ForeignKey().Match(connection.Commands.Single().CommandText);
            Assert.Equal((await ForeignKeyOf<ParcelNote>("ParcelNotes_eu")).Name, match.Groups[1].Value);
            Assert.NotEqual("FK_ParcelNotes_Parcels", match.Groups[1].Value);
        }
    }
}
