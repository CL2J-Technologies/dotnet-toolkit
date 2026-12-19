using System.Data.Common;
using System.Globalization;
using cl2j.Database.DataAnnotations;
using cl2j.Database.IntegrationTests;
using cl2j.Database.Keys;
using MySqlConnector;
using Xunit;

namespace cl2j.Database.MySql.IntegrationTests
{
    /// <summary>A Guid key and Guid properties on the column types the provider declares.</summary>
    [Table("My_GuidDefault")]
    public sealed class MyGuidDefaultRow
    {
        [Column(Name = "Id", Key = KeyType.Key)]
        public Guid Id { get; set; }

        [Column(Name = "Value")]
        public Guid Value { get; set; }

        [Column(Name = "Optional")]
        public Guid? Optional { get; set; }
    }

    /// <summary>The <c>binary(16)</c> columns a caller declares for <c>GuidFormat=Binary16</c>.</summary>
    [Table("My_GuidBinary")]
    public sealed class MyGuidBinaryRow
    {
        [Column(Name = "Id", TypeName = "binary(16)", Key = KeyType.Key, KeySource = KeySource.Caller)]
        public Guid Id { get; set; }

        [Column(Name = "Value", TypeName = "binary(16)")]
        public Guid Value { get; set; }

        [Column(Name = "Optional", TypeName = "binary(16)")]
        public Guid? Optional { get; set; }
    }

    /// <summary><c>varbinary(16)</c> columns, with a required and an optional Guid: they are not read the same way.</summary>
    [Table("My_GuidVarBinary")]
    public sealed class MyGuidVarBinaryRow
    {
        [Column(Name = "Id", TypeName = "varbinary(16)", Key = KeyType.Key, KeySource = KeySource.Caller)]
        public Guid Id { get; set; }

        [Column(Name = "Value", TypeName = "varbinary(16)", Required = true)]
        public Guid Value { get; set; }

        [Column(Name = "Optional", TypeName = "varbinary(16)")]
        public Guid? Optional { get; set; }
    }

    /// <summary>A required <c>Guid?</c>: it has no typed getter, so it is read like an optional one.</summary>
    [Table("My_GuidRequiredNullable")]
    public sealed class MyGuidRequiredNullableRow
    {
        [Column(Name = "Id", TypeName = "varbinary(16)", Key = KeyType.Key, KeySource = KeySource.Caller)]
        public Guid Id { get; set; }

        [Column(Name = "Value", TypeName = "varbinary(16)", Required = true)]
        public Guid? Value { get; set; }
    }

    /// <summary>A Guid key the library generates, on <c>varbinary(16)</c>.</summary>
    [Table("My_GuidGenerated")]
    public sealed class MyGuidGeneratedRow
    {
        [Column(Name = "Id", TypeName = "varbinary(16)", KeyGenerator = typeof(GuidV7KeyGenerator))]
        public Guid Id { get; set; }
    }

    /// <summary>A <c>byte[]</c> of 16 bytes, which the provider declares <c>varbinary(16)</c>.</summary>
    [Table("My_Hash")]
    public sealed class MyHashRow
    {
        [Column(Name = "Id", Key = KeyType.Key, Length = 20)]
        public string Id { get; set; } = string.Empty;

        [Column(Name = "Hash", Length = 16)]
        public byte[] Hash { get; set; } = [];
    }

    /// <summary>
    ///     How a <see cref="Guid"/> is stored and read, under the default <c>GuidFormat</c> and under
    ///     <c>Binary16</c>, by the three write paths.
    /// </summary>
    [Collection(MySqlTestGroup.Name)]
    public class GuidFormatTests(MySqlFixture fixture) : IAsyncLifetime
    {
        private static readonly TestTable[] Tables =
        [
            TestTable.Of<MyGuidDefaultRow>(), TestTable.Of<MyGuidBinaryRow>(), TestTable.Of<MyGuidVarBinaryRow>(), TestTable.Of<MyHashRow>(), TestTable.Of<MyGuidGeneratedRow>(), TestTable.Of<MyGuidRequiredNullableRow>(),
        ];

        private static readonly Guid Key = new("00112233-4455-6677-8899-aabbccddeeff");
        private static readonly Guid Value = new("10213243-5465-7687-98a9-bacbdcedfe0f");

        public static TheoryData<string> Writes => new() { "insert", "batched", "bulkcopy" };

        public async ValueTask InitializeAsync() => await DropAll();

        public async ValueTask DisposeAsync()
        {
            await DropAll();
            GC.SuppressFinalize(this);
        }

        private async Task DropAll()
        {
            await using var connection = await fixture.OpenAsync();
            var session = fixture.Database.Use(connection);
            foreach (var table in Tables)
                await table.DropIfExists(session, CancellationToken.None);
        }

        private async Task<DbConnection> Open(string how, MySqlGuidFormat format = MySqlGuidFormat.Default)
        {
            var connectionString = how == "bulkcopy" ? fixture.BulkCopyConnectionString : fixture.ConnectionString;
            var builder = new MySqlConnectionStringBuilder(connectionString) { GuidFormat = format };
            return await MySqlFixture.OpenAsync(builder.ConnectionString);
        }

        private async Task Write<T>(DbConnection connection, string how, T row) where T : class
        {
            if (how == "insert")
                await fixture.Database.Use(connection).Table<T>().Insert(row);
            else
                await fixture.Database.Use(connection).Table<T>().BulkInsert([row]);
        }

        private static async Task<string> Raw(DbConnection connection, string sql)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            return Convert.ToString(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken), CultureInfo.InvariantCulture) ?? "<null>";
        }

        private static Task<string> ColumnType(DbConnection connection, string table, string column) => Raw(connection,
            $"SELECT COLUMN_TYPE FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = '{table}' AND COLUMN_NAME = '{column}'");

        [Theory]
        [MemberData(nameof(Writes))]
        public async Task By_default_a_Guid_is_char_36_text_and_the_server_supplies_a_Guid_key(string how)
        {
            await using var connection = await Open(how);
            var session = fixture.Database.Use(connection);
            await session.Table<MyGuidDefaultRow>().CreateTable(TestContext.Current.CancellationToken);

            await Write(connection, how, new MyGuidDefaultRow { Value = Value, Optional = Value });

            Assert.Equal("char(36)", await ColumnType(connection, "My_GuidDefault", "Id"));
            Assert.Equal("char(36)", await ColumnType(connection, "My_GuidDefault", "Value"));
            Assert.Equal(Value.ToString(), await Raw(connection, "SELECT `Value` FROM `My_GuidDefault`"));

            var read = Assert.Single(await session.Table<MyGuidDefaultRow>().Query(TestContext.Current.CancellationToken));
            Assert.Equal(Value, read.Value);
            Assert.Equal(Value, read.Optional);
            Assert.NotEqual(Guid.Empty, read.Id);
            Assert.Equal(Value, (await session.Table<MyGuidDefaultRow>().QueryKey(read.Id, TestContext.Current.CancellationToken))!.Value);
        }

        [Theory]
        [MemberData(nameof(Writes))]
        public async Task Under_Binary16_a_binary_16_column_holds_the_bytes_in_the_order_they_are_written(string how)
        {
            await using var connection = await Open(how, MySqlGuidFormat.Binary16);
            var session = fixture.Database.Use(connection);
            await session.Table<MyGuidBinaryRow>().CreateTable(TestContext.Current.CancellationToken);

            await Write(connection, how, new MyGuidBinaryRow { Id = Key, Value = Value, Optional = Value });

            Assert.Equal("00112233445566778899AABBCCDDEEFF", await Raw(connection, "SELECT HEX(`Id`) FROM `My_GuidBinary`"));
            Assert.Equal("102132435465768798A9BACBDCEDFE0F", await Raw(connection, "SELECT HEX(`Value`) FROM `My_GuidBinary`"));

            var read = await session.Table<MyGuidBinaryRow>().QueryKey(Key, TestContext.Current.CancellationToken);
            Assert.Equal(Key, read!.Id);
            Assert.Equal(Value, read.Value);
            Assert.Equal(Value, read.Optional);
        }

        [Theory]
        [MemberData(nameof(Writes))]
        public async Task Under_Binary16_an_optional_Guid_is_read_from_a_varbinary_16_column(string how)
        {
            //MySqlConnector 3.0: GetValue hands back the bytes of a varbinary(16), where 2.x made a
            //Guid of them. The library then reads the column again through GetGuid.
            await using var connection = await Open(how, MySqlGuidFormat.Binary16);
            var session = fixture.Database.Use(connection);
            await session.Table<MyGuidVarBinaryRow>().CreateTable(TestContext.Current.CancellationToken);
            await Write(connection, how, new MyGuidVarBinaryRow { Id = Key, Value = Value, Optional = Value });

            var read = await session.Table<MyGuidVarBinaryRow>().QueryKey(Key, TestContext.Current.CancellationToken);

            Assert.Equal(Value, read!.Optional);
            Assert.Equal("102132435465768798A9BACBDCEDFE0F", await Raw(connection, "SELECT HEX(`Optional`) FROM `My_GuidVarBinary`"));
        }

        [Theory]
        [MemberData(nameof(Writes))]
        public async Task Under_Binary16_a_required_nullable_Guid_is_read_from_a_varbinary_16_column_too(string how)
        {
            await using var connection = await Open(how, MySqlGuidFormat.Binary16);
            var session = fixture.Database.Use(connection);
            await session.Table<MyGuidRequiredNullableRow>().CreateTable(TestContext.Current.CancellationToken);
            await Write(connection, how, new MyGuidRequiredNullableRow { Id = Key, Value = Value });

            Assert.Equal(Value, (await session.Table<MyGuidRequiredNullableRow>().QueryKey(Key, TestContext.Current.CancellationToken))!.Value);
        }

        [Theory]
        [MemberData(nameof(Writes))]
        public async Task Under_Binary16_a_generated_Guid_key_is_read_from_a_varbinary_16_column(string how)
        {
            //A key with a generator is read as an optional column.
            await using var connection = await Open(how, MySqlGuidFormat.Binary16);
            var session = fixture.Database.Use(connection);
            await session.Table<MyGuidGeneratedRow>().CreateTable(TestContext.Current.CancellationToken);
            var row = new MyGuidGeneratedRow();
            await Write(connection, how, row);

            Assert.NotEqual(Guid.Empty, row.Id);
            Assert.Equal(row.Id, Assert.Single(await session.Table<MyGuidGeneratedRow>().Query(TestContext.Current.CancellationToken)).Id);
        }

        [Fact]
        public async Task Under_Binary16_a_key_and_a_required_Guid_are_still_read_from_a_varbinary_16_column()
        {
            //Those are read through GetGuid. The optional column is NULL, so it is not converted.
            await using var connection = await Open("insert", MySqlGuidFormat.Binary16);
            var session = fixture.Database.Use(connection);
            await session.Table<MyGuidVarBinaryRow>().CreateTable(TestContext.Current.CancellationToken);
            await session.Table<MyGuidVarBinaryRow>().Insert(new MyGuidVarBinaryRow { Id = Key, Value = Value }, TestContext.Current.CancellationToken);

            var read = await session.Table<MyGuidVarBinaryRow>().QueryKey(Key, TestContext.Current.CancellationToken);

            Assert.Equal(Key, read!.Id);
            Assert.Equal(Value, read.Value);
            Assert.Null(read.Optional);
        }

        [Theory]
        [MemberData(nameof(Writes))]
        public async Task Under_Binary16_a_16_byte_array_on_varbinary_16_is_read_as_bytes(string how)
        {
            //MySqlConnector 2.x handed back a Guid here, and the byte[] property could not be read.
            await using var connection = await Open(how, MySqlGuidFormat.Binary16);
            var session = fixture.Database.Use(connection);
            await session.Table<MyHashRow>().CreateTable(TestContext.Current.CancellationToken);
            var hash = Value.ToByteArray();

            await Write(connection, how, new MyHashRow { Id = "r", Hash = hash });

            Assert.Equal("varbinary(16)", await ColumnType(connection, "My_Hash", "Hash"));
            Assert.Equal(hash, (await session.Table<MyHashRow>().QueryKey("r", TestContext.Current.CancellationToken))!.Hash);
        }

        [Fact]
        public async Task Under_Binary16_a_bulk_copy_writes_32_hex_digits_to_the_default_char_36_column()
        {
            //Where an INSERT fails, the load stores the hexadecimal of the 16 bytes as text, without hyphens.
            await using var connection = await Open("bulkcopy", MySqlGuidFormat.Binary16);
            var session = fixture.Database.Use(connection);
            await session.Table<MyGuidDefaultRow>().CreateTable(TestContext.Current.CancellationToken);

            await session.Table<MyGuidDefaultRow>().BulkInsert([new MyGuidDefaultRow { Value = Value }], TestContext.Current.CancellationToken);

            Assert.Equal("102132435465768798A9BACBDCEDFE0F", await Raw(connection, "SELECT `Value` FROM `My_GuidDefault`"));
        }

        [Theory]
        [InlineData("insert")]
        [InlineData("batched")]
        public async Task Under_Binary16_and_NO_BACKSLASH_ESCAPES_a_Guid_keeps_its_bytes(string how)
        {
            //The first bytes are a quote and a backslash, which only one of the two modes escapes.
            var id = new Guid("275c2700-5c00-2722-005c-27005c27005c");
            var builder = new MySqlConnectionStringBuilder(fixture.ConnectionString)
            {
                GuidFormat = MySqlGuidFormat.Binary16,
                NoBackslashEscapes = true,
            };
            await using var connection = await MySqlFixture.OpenAsync(builder.ConnectionString);
            var session = fixture.Database.Use(connection);
            await Raw(connection, "SET SESSION sql_mode = CONCAT(@@sql_mode, ',NO_BACKSLASH_ESCAPES')");
            await session.Table<MyGuidBinaryRow>().CreateTable(TestContext.Current.CancellationToken);

            await Write(connection, how, new MyGuidBinaryRow { Id = id, Value = id });

            Assert.Equal("275C27005C002722005C27005C27005C", await Raw(connection, "SELECT HEX(`Value`) FROM `My_GuidBinary`"));
            Assert.Equal(id, (await session.Table<MyGuidBinaryRow>().QueryKey(id, TestContext.Current.CancellationToken))!.Value);
        }

        [Theory]
        [InlineData("insert")]
        [InlineData("batched")]
        public async Task Under_Binary16_an_INSERT_does_not_store_a_Guid_in_the_default_char_36_column(string how)
        {
            //The default column type is for the default GuidFormat. These 16 bytes are not utf8mb4 text;
            //bytes that happen to be would be stored as 16 characters instead.
            await using var connection = await Open(how, MySqlGuidFormat.Binary16);
            var session = fixture.Database.Use(connection);
            await session.Table<MyGuidDefaultRow>().CreateTable(TestContext.Current.CancellationToken);

            var ex = await Assert.ThrowsAsync<MySqlException>(() => Write(connection, how, new MyGuidDefaultRow { Value = new Guid("f0e1d2c3-b4a5-9687-78f9-eadbccbdae9f") }));

            Assert.Contains("Value", ex.Message, StringComparison.Ordinal);

            Assert.Equal("0", await Raw(connection, "SELECT COUNT(*) FROM `My_GuidDefault`"));
        }
    }
}
