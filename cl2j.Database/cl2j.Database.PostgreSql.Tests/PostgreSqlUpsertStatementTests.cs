using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Descriptors;
using cl2j.Database.Keys;
using Xunit;

namespace cl2j.Database.PostgreSql.Tests
{
    /// <summary>The text of <c>Upsert</c> and <c>InsertIfNotExists</c> on PostgreSQL (#238).</summary>
    public class PostgreSqlUpsertStatementTests
    {
        private sealed class Product
        {
            [Column(IsKey = true, Length = 40)]
            public string Id { get; set; } = string.Empty;

            public string Code { get; set; } = string.Empty;

            public string Label { get; set; } = string.Empty;
        }

        private sealed class Numbered
        {
            [Column(IsKey = true, KeySource = KeySource.Server)]
            public int Id { get; set; }

            public string Code { get; set; } = string.Empty;
        }

        private sealed class Line
        {
            [Column(IsKey = true)]
            public int Order { get; set; }

            [Column(IsKey = true)]
            public int Number { get; set; }

            public string Label { get; set; } = string.Empty;
        }

        private sealed class Heap
        {
            public string Code { get; set; } = string.Empty;

            public string Label { get; set; } = string.Empty;
        }

        private static readonly PostgreSqlCommandBuilder Builder = new();

        private static UpsertDescriptor Of<T>(string[]? match = null, string[]? insertOnly = null)
            => UpsertDescriptor.Create(TableDescriptorFactory.Create(typeof(T), Builder.DatabaseFormatter), match, insertOnly);

        private static string Upsert<T>(string[]? match = null, string[]? insertOnly = null)
            => Builder.GetUpsertStatement(Of<T>(match, insertOnly)).Text;

        private static string InsertIfNotExists<T>(string[]? match = null)
            => Builder.GetInsertIfNotExistsStatement(Of<T>(match)).Text;

        private const string Insert = "INSERT INTO \"Product\" (\"Id\",\"Code\",\"Label\") VALUES (@Id,@Code,@Label)";

        [Fact]
        public void The_key_is_the_conflict_and_nothing_is_read_back()
            => Assert.Equal(
                Insert + " ON CONFLICT (\"Id\") DO UPDATE SET \"Code\"=EXCLUDED.\"Code\", \"Label\"=EXCLUDED.\"Label\"",
                Upsert<Product>());

        [Fact]
        public void Another_match_reads_the_stored_key_back()
            => Assert.Equal(
                Insert + " ON CONFLICT (\"Code\") DO UPDATE SET \"Label\"=EXCLUDED.\"Label\" RETURNING \"Id\"",
                Upsert<Product>(match: ["Code"]));

        [Fact]
        public void A_table_without_a_key_has_none_to_read_back()
            => Assert.EndsWith("ON CONFLICT (\"Code\") DO UPDATE SET \"Label\"=EXCLUDED.\"Label\"", Upsert<Heap>(match: ["Code"]), StringComparison.Ordinal);

        [Fact]
        public void Nothing_left_to_update_does_nothing()
            => Assert.Equal(
                "INSERT INTO \"Line\" (\"Order\",\"Number\",\"Label\") VALUES (@Order,@Number,@Label) ON CONFLICT (\"Order\",\"Number\") DO NOTHING",
                Upsert<Line>(insertOnly: ["Label"]));

        //DO NOTHING answers no row, and the key has to be read. The row is assigned its own value:
        //that of the call may differ by case, and nothing is to change.
        [Fact]
        public void Nothing_left_to_update_still_reads_the_key_of_another_match()
            => Assert.Equal(
                Insert + " ON CONFLICT (\"Code\") DO UPDATE SET \"Code\"=\"Product\".\"Code\" RETURNING \"Id\"",
                Upsert<Product>(match: ["Code"], insertOnly: ["Label"]));

        [Fact]
        public void Insert_if_not_exists_answers_one_row_when_it_added()
            => Assert.Equal(Insert + " ON CONFLICT (\"Id\") DO NOTHING RETURNING 1", InsertIfNotExists<Product>());

        [Fact]
        public void Insert_if_not_exists_answers_the_identity_of_the_row_it_added()
            => Assert.Equal(
                "INSERT INTO \"Numbered\" (\"Code\") VALUES (@Code) ON CONFLICT (\"Code\") DO NOTHING RETURNING \"Id\"",
                InsertIfNotExists<Numbered>(match: ["Code"]));
    }
}
