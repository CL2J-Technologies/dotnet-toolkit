using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;
using cl2j.Database.Exceptions;
using cl2j.Database.Keys;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     A key generator that returns <c>null</c> is refused where its value is asked for, with a
    ///     message that names the generator and the key, rather than a bare
    ///     <see cref="NullReferenceException"/> further on.
    /// </summary>
    public class NullKeyGeneratorTests
    {
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        private static RecordingDbConnection Connect(ICommandBuilder builder)
        {
            var connection = new RecordingDbConnection();
            DatabaseConnectionContext.Attach(connection, new DatabaseContext(builder, new DatabaseOptions(), NullLogger.Instance));
            return connection;
        }

        private static void AssertNamesTheGeneratorAndTheKey(DatabaseException exception)
        {
            Assert.Contains(nameof(NullKeyGenerator), exception.Message, StringComparison.Ordinal);
            Assert.Contains($"{nameof(NkRow)}.{nameof(NkRow.Id)}", exception.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task Insert_refuses_a_null_key_and_sends_nothing()
        {
            var connection = Connect(new TestProviderCommandBuilder());

            var exception = await Assert.ThrowsAsync<DatabaseException>(() => connection.Insert(new NkRow(), Token));

            AssertNamesTheGeneratorAndTheKey(exception);
            Assert.Empty(connection.Commands);
        }

        [Fact]
        public async Task BulkInsert_refuses_a_null_key_and_writes_nothing()
        {
            var builder = new TestProviderCommandBuilder();
            var connection = Connect(builder);

            var exception = await Assert.ThrowsAsync<DatabaseException>(() => connection.BulkInsert([new NkRow()], Token));

            AssertNamesTheGeneratorAndTheKey(exception);
            Assert.Null(builder.LastBulk);
        }

        [Fact]
        public async Task NewKey_of_TKey_refuses_a_null_key()
        {
            var connection = Connect(new TestProviderCommandBuilder());

            var exception = await Assert.ThrowsAsync<DatabaseException>(() => connection.Table<NkRow>().NewKey<string>(Token));

            AssertNamesTheGeneratorAndTheKey(exception);
        }

        [Fact]
        public async Task NewKey_of_TKey_on_a_database_refuses_a_null_key()
        {
            var database = new RecordingDatabase(new TestProviderCommandBuilder());

            var exception = await Assert.ThrowsAsync<DatabaseException>(() => database.Table<NkRow>().NewKey<string>(Token));

            AssertNamesTheGeneratorAndTheKey(exception);
        }

        [Fact]
        public async Task NewKey_of_a_string_refuses_a_null_key()
        {
            var connection = Connect(new TestProviderCommandBuilder());

            var exception = await Assert.ThrowsAsync<DatabaseException>(() => connection.NewKey<NkRow>());

            AssertNamesTheGeneratorAndTheKey(exception);
        }

        public sealed class NullKeyGenerator : KeyGenerator<string>
        {
            public override string NewKey(ColumnDescriptor column) => null!;
        }

        [Table("NkRow")]
        private sealed class NkRow
        {
            [Column(KeyGenerator = typeof(NullKeyGenerator), Length = 50)]
            public string Id { get; set; } = "";

            [Column(Length = 20)]
            public string Label { get; set; } = "";
        }
    }
}
