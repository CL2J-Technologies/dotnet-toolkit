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
    ///     A driver can hand back a <see cref="DateOnly"/> from <c>GetValue</c> for a <c>date</c> column
    ///     whose <c>GetDateTime</c> gives the <see cref="DateTime"/> of its first instant: Npgsql does
    ///     (issue #167). Both readers, the generated and the run-time one, read it into a
    ///     <see cref="DateTime"/> property of any shape.
    /// </summary>
    public class DateOnlyAsDateTimeReaderTests
    {
        private static readonly DateOnly Date = new(2026, 3, 4);
        private static readonly DateTime Instant = new(2026, 3, 4, 13, 30, 15, DateTimeKind.Utc);

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void A_DateOnly_is_read_as_the_DateTime_of_its_first_instant(bool generated)
        {
            using var data = new DatesReader(Row(typeof(DateOnly), 1, Date, Date, Date, Date));

            var row = ReadOne(data, generated);

            var expected = new DateTime(2026, 3, 4, 0, 0, 0, DateTimeKind.Unspecified);
            Assert.Equal(expected, row.Optional);
            Assert.Equal(DateTimeKind.Unspecified, row.Optional.Kind);
            Assert.Equal(expected, row.Nullable);
            Assert.Equal(DateTimeKind.Unspecified, row.Nullable!.Value.Kind);
            Assert.Equal(expected, row.RequiredMaybe);
            Assert.Equal(DateTimeKind.Unspecified, row.RequiredMaybe!.Value.Kind);
            //The required column that is not nullable is read through GetDateTime, which is what a DateOnly is made equal to.
            Assert.Equal(expected, row.Required);
            Assert.Equal([4], data.DateTimeReads);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void A_DateTime_is_passed_through_with_its_kind(bool generated)
        {
            using var data = new DatesReader(Row(typeof(DateTime), 1, Instant, Instant, Instant, Instant));

            var row = ReadOne(data, generated);

            Assert.Equal(Instant, row.Optional);
            Assert.Equal(DateTimeKind.Utc, row.Optional.Kind);
            Assert.Equal(DateTimeKind.Utc, row.Nullable!.Value.Kind);
            Assert.Equal(DateTimeKind.Utc, row.RequiredMaybe!.Value.Kind);
            Assert.Equal(Instant, row.Required);
            Assert.Equal([4], data.DateTimeReads);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void A_NULL_optional_DateTime_reads_as_the_default(bool generated)
        {
            using var data = new DatesReader(Row(typeof(DateOnly), 1, DBNull.Value, DBNull.Value, Date, Date));

            var row = ReadOne(data, generated);

            Assert.Equal(default, row.Optional);
            Assert.Null(row.Nullable);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Another_type_than_a_date_is_still_an_invalid_cast(bool generated)
        {
            using var data = new DatesReader(Row(typeof(string), 1, "2026-03-04", "2026-03-04", "2026-03-04", "2026-03-04"));

            Assert.Throws<InvalidCastException>(() => ReadOne(data, generated));
        }

        [Fact]
        public void The_conversion_helper_takes_a_DateTime_or_a_DateOnly_and_nothing_else()
        {
            Assert.Equal(Instant, DbReaderValues.ToDateTime(Instant));
            Assert.Equal(DateTimeKind.Utc, DbReaderValues.ToDateTime(Instant).Kind);
            Assert.Equal(DateTimeKind.Unspecified, DbReaderValues.ToDateTime(Date).Kind);
            Assert.Equal(new DateTime(2026, 3, 4), DbReaderValues.ToDateTime(Date));
            Assert.Throws<InvalidCastException>(() => DbReaderValues.ToDateTime(5));
        }

        private static DataTable Row(Type type, params object[] values)
        {
            var table = new DataTable();
            foreach (var name in new[] { "Id", "Optional", "Nullable", "RequiredMaybe", "Required" })
            {
                var column = table.Columns.Add(name, name == "Id" ? typeof(int) : type);
                //The default mode drops the kind of a DateTime.
                if (column.DataType == typeof(DateTime))
                    column.DateTimeMode = DataSetDateTime.Utc;
            }
            table.Rows.Add(values);
            return table;
        }

        private static DatesRow ReadOne(DbDataReader data, bool generated)
        {
            TestProviders.RegisterSqlServer();
            var formatter = CommandBuilderFactory.GetCommandBuilder(new SqlConnection()).DatabaseFormatter;
            var descriptor = TableDescriptorFactory.Create(typeof(DatesRow), formatter);
            var reader = generated ? DbReaderExtensions.GetRowReader<DatesRow>(descriptor) : RuntimeRowReader.Create<DatesRow>(descriptor);
            Assert.Equal(generated, reader.IsGenerated);

            var ordinals = reader.GetOrdinals(data);
            Assert.True(data.Read());
            return reader.Read(data, ordinals);
        }

        [Table("Dates")]
        public sealed class DatesRow
        {
            [Column(KeySource = KeySource.Caller)]
            public int Id { get; set; }

            public DateTime Optional { get; set; }

            public DateTime? Nullable { get; set; }

            [Column(Required = true)]
            public DateTime? RequiredMaybe { get; set; }

            [Column(Required = true)]
            public DateTime Required { get; set; }
        }

        //GetValue hands back what the table holds; GetDateTime makes a DateTime of a DateOnly, as Npgsql does.
        private sealed class DatesReader(DataTable table) : DbDataReader
        {
            private readonly DataTableReader inner = table.CreateDataReader();

            public List<int> DateTimeReads { get; } = [];

            public override DateTime GetDateTime(int ordinal)
            {
                DateTimeReads.Add(ordinal);
                return inner.GetValue(ordinal) is DateOnly date ? date.ToDateTime(TimeOnly.MinValue) : inner.GetDateTime(ordinal);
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
            public override decimal GetDecimal(int ordinal) => inner.GetDecimal(ordinal);
            public override double GetDouble(int ordinal) => inner.GetDouble(ordinal);
            public override IEnumerator GetEnumerator() => ((IEnumerable)inner).GetEnumerator();
            public override Type GetFieldType(int ordinal) => inner.GetFieldType(ordinal);
            public override float GetFloat(int ordinal) => inner.GetFloat(ordinal);
            public override Guid GetGuid(int ordinal) => inner.GetGuid(ordinal);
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
