using cl2j.Database.DataAnnotations;
using cl2j.Database.Descriptors;
using cl2j.Database.Keys;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     Whether a key column is already <c>NOT NULL</c> is read from the descriptor, not from the
    ///     text <c>GetColumnKeyType</c> returns: a provider that overrides it with a declaration that
    ///     does not end in <c>NOT NULL</c> still gets one <c>NOT NULL</c> on a <c>Required</c> key.
    /// </summary>
    public class KeyDeclarationNotNullTests
    {
        private static string ColumnLine(Type type, string column)
            => new NotNullPrimaryKeyBuilder().GetCreateTableStatement(type).Text
                .Replace("\r\n", "\n", StringComparison.Ordinal)
                .Split('\n')
                .Single(line => line.Contains($"`{column}`", StringComparison.Ordinal) && !line.Contains("CONSTRAINT", StringComparison.Ordinal));

        private static int CountNotNull(string text)
            => text.Split("NOT NULL", StringSplitOptions.None).Length - 1;

        [Fact]
        public void A_required_key_is_NOT_NULL_once_when_the_provider_declares_it_with_more_after_it()
        {
            var line = ColumnLine(typeof(KdCallerRow), "Id");

            Assert.Contains("CHAR(36) NOT NULL PRIMARY KEY", line, StringComparison.Ordinal);
            Assert.Equal(1, CountNotNull(line));
        }

        [Fact]
        public void A_required_key_the_server_supplies_still_gets_its_NOT_NULL_from_Required()
        {
            var line = ColumnLine(typeof(KdServerRow), "Id");

            Assert.Contains("INT AUTO PK NOT NULL", line, StringComparison.Ordinal);
            Assert.Equal(1, CountNotNull(line));
        }

        //A provider whose declaration of a key the server does not supply carries more after its
        //NOT NULL.
        private sealed class NotNullPrimaryKeyBuilder : TestProviderCommandBuilder
        {
            public override string GetColumnKeyType(ColumnDescriptor column)
                => column.KeySource == KeySource.Server ? base.GetColumnKeyType(column) : " NOT NULL PRIMARY KEY";
        }

        [Table("KdCaller")]
        private sealed class KdCallerRow
        {
            [Column(KeySource = KeySource.Caller, Required = true)]
            public Guid Id { get; set; }
        }

        [Table("KdServer")]
        private sealed class KdServerRow
        {
            [Column(Key = KeyType.Key, Required = true)]
            public int Id { get; set; }
        }
    }
}
