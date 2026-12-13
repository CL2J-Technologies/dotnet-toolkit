using System.Collections;
using System.Data;
using System.Data.Common;
using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Descriptors;
using cl2j.Database.Helpers;
using cl2j.Database.Keys;
using Microsoft.Data.SqlClient;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     A driver can hand back the bytes of a column from <c>GetValue</c> and still make a Guid of
    ///     them through <c>GetGuid</c>: MySqlConnector 3 on a <c>varbinary(16)</c> under
    ///     <c>GuidFormat=Binary16</c> (issue #220). Both readers, the generated and the run-time one.
    /// </summary>
    public class GuidBytesReaderTests
    {
        private static readonly Guid Key = new("00112233-4455-6677-8899-aabbccddeeff");
        private static readonly Guid Value = new("10213243-5465-7687-98a9-bacbdcedfe0f");

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void A_Guid_handed_back_as_bytes_is_read_again_through_GetGuid(bool generated)
        {
            var bytes = Value.ToByteArray(bigEndian: true);
            using var data = new BytesGuidReader(Row(typeof(byte[]), Key.ToByteArray(bigEndian: true), bytes, bytes, bytes, bytes));

            var row = ReadOne(data, generated);

            Assert.Equal(Key, row.Id);
            Assert.Equal(Value, row.Plain);
            Assert.Equal(Value, row.Optional);
            Assert.Equal(Value, row.RequiredMaybe);
            Assert.Equal(Value, row.Required);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void A_Guid_handed_back_as_a_Guid_is_not_read_twice(bool generated)
        {
            using var data = new BytesGuidReader(Row(typeof(Guid), Key, Value, Value, Value, Value));

            var row = ReadOne(data, generated);

            Assert.Equal(Key, row.Id);
            Assert.Equal(Value, row.Plain);
            Assert.Equal(Value, row.Optional);
            Assert.Equal(Value, row.RequiredMaybe);
            //Only the required, non-nullable column is read through the typed getter.
            Assert.Equal([4], data.GuidReads);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void A_NULL_optional_Guid_reads_as_the_default(bool generated)
        {
            using var data = new BytesGuidReader(Row(typeof(Guid), Key, DBNull.Value, DBNull.Value, Value, Value));

            var row = ReadOne(data, generated);

            Assert.Equal(Guid.Empty, row.Plain);
            Assert.Null(row.Optional);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Another_type_than_bytes_is_still_an_invalid_cast(bool generated)
        {
            var text = Value.ToString();
            using var data = new BytesGuidReader(Row(typeof(string), text, text, text, text, text));

            Assert.Throws<InvalidCastException>(() => ReadOne(data, generated));
            Assert.Empty(data.GuidReads);
        }

        private static DataTable Row(Type type, params object[] values)
        {
            var table = new DataTable();
            foreach (var name in new[] { "Id", "Plain", "Optional", "RequiredMaybe", "Required" })
                table.Columns.Add(name, type);
            table.Rows.Add(values);
            return table;
        }

        private static GuidBytesRow ReadOne(DbDataReader data, bool generated)
        {
            TestProviders.RegisterSqlServer();
            var formatter = CommandBuilderFactory.GetCommandBuilder(new SqlConnection()).DatabaseFormatter;
            var descriptor = TableDescriptorFactory.Create(typeof(GuidBytesRow), formatter);
            var reader = generated ? DbReaderExtensions.GetRowReader<GuidBytesRow>(descriptor) : RuntimeRowReader.Create<GuidBytesRow>(descriptor);
            Assert.Equal(generated, reader.IsGenerated);

            var ordinals = reader.GetOrdinals(data);
            Assert.True(data.Read());
            return reader.Read(data, ordinals);
        }

        [Table("GuidBytes")]
        public sealed class GuidBytesRow
        {
            //A key with a generator is read as an optional column.
            [Column(KeyGenerator = typeof(GuidV7KeyGenerator))]
            public Guid Id { get; set; }

            public Guid Plain { get; set; }

            public Guid? Optional { get; set; }

            [Column(Required = true)]
            public Guid? RequiredMaybe { get; set; }

            [Column(Required = true)]
            public Guid Required { get; set; }
        }

        //GetValue hands back what the table holds; GetGuid makes a Guid of bytes, as a driver does.
        private sealed class BytesGuidReader(DataTable table) : DbDataReader
        {
            private readonly DataTableReader inner = table.CreateDataReader();

            public List<int> GuidReads { get; } = [];

            public override Guid GetGuid(int ordinal)
            {
                GuidReads.Add(ordinal);
                return inner.GetValue(ordinal) is byte[] bytes ? new Guid(bytes, bigEndian: true) : (Guid)inner.GetValue(ordinal);
            }

            public override int Depth => inner.Depth;
            public override int FieldCount => inner.FieldCount;
            public override bool HasRows => inner.HasRows;
            public override bool IsClosed => inner.IsClosed;
            public override int RecordsAffected => inner.RecordsAffected;
            public override object this[int ordinal] => inner[ordinal];
            public override object this[string name] => inner[name];
            public override bool GetBoolean(int ordinal) => inner.GetBoolean(ordinal);
            public override byte GetByte(int ordinal) => inner.GetByte(ordinal);
            public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length)
                => inner.GetBytes(ordinal, dataOffset, buffer, bufferOffset, length);
            public override char GetChar(int ordinal) => inner.GetChar(ordinal);
            public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length)
                => inner.GetChars(ordinal, dataOffset, buffer, bufferOffset, length);
            public override string GetDataTypeName(int ordinal) => inner.GetDataTypeName(ordinal);
            public override DateTime GetDateTime(int ordinal) => inner.GetDateTime(ordinal);
            public override decimal GetDecimal(int ordinal) => inner.GetDecimal(ordinal);
            public override double GetDouble(int ordinal) => inner.GetDouble(ordinal);
            public override IEnumerator GetEnumerator() => ((IEnumerable)inner).GetEnumerator();
            public override Type GetFieldType(int ordinal) => inner.GetFieldType(ordinal);
            public override float GetFloat(int ordinal) => inner.GetFloat(ordinal);
            public override short GetInt16(int ordinal) => inner.GetInt16(ordinal);
            public override int GetInt32(int ordinal) => inner.GetInt32(ordinal);
            public override long GetInt64(int ordinal) => inner.GetInt64(ordinal);
            public override string GetName(int ordinal) => inner.GetName(ordinal);
            public override int GetOrdinal(string name) => inner.GetOrdinal(name);
            public override string GetString(int ordinal) => inner.GetString(ordinal);
            public override object GetValue(int ordinal) => inner.GetValue(ordinal);
            public override int GetValues(object[] values) => inner.GetValues(values);
            public override bool IsDBNull(int ordinal) => inner.IsDBNull(ordinal);
            public override bool NextResult() => inner.NextResult();
            public override bool Read() => inner.Read();

            protected override void Dispose(bool disposing)
            {
                inner.Dispose();
                base.Dispose(disposing);
            }
        }
    }
}
