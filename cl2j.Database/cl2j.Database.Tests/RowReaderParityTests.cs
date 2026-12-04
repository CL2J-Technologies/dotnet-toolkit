using System.Data;
using System.Reflection;
using System.Text.Json;
using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Descriptors;
using cl2j.Database.Exceptions;
using cl2j.Database.Helpers;
using cl2j.Database.TypeMatrix;
using Microsoft.Data.SqlClient;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     The two row readers side by side: the one the source generator wrote for an entity of this
    ///     project, and the one built at run time for a type the generator did not see. Each case reads
    ///     the same row through both and requires the same values, or the same exception. Between them
    ///     they cover every mapped type on its three branches (optional, required, nullable) and every
    ///     shape another provider hands back (a short for a byte, a DateTime for a DateTimeOffset, a
    ///     double for a float), so a divergence in either reader shows up here, without a server.
    /// </summary>
    public class RowReaderParityTests
    {
        private static TableDescriptor Describe(Type type)
        {
            TestProviders.RegisterSqlServer();
            var formatter = CommandBuilderFactory.GetCommandBuilder(new SqlConnection()).DatabaseFormatter;
            return TableDescriptorFactory.Create(type, formatter);
        }

        private static DataTable Matrix(Type provider, object? v, object? r, object? n)
        {
            var table = new DataTable();
            table.Columns.Add("Id", typeof(int));
            table.Columns.Add("V", provider);
            table.Columns.Add("R", provider);
            table.Columns.Add("N", provider);
            table.Rows.Add(1, v ?? DBNull.Value, r ?? DBNull.Value, n ?? DBNull.Value);
            return table;
        }

        //Row type, the type the provider hands back, and the values of V, R and N (null is a database NULL).
        public static TheoryData<string, Type, Type, object?, object?, object?> MatrixCases()
        {
            var data = new TheoryData<string, Type, Type, object?, object?, object?>();
            void Add(string name, Type row, Type provider, object? v, object? r, object? n) => data.Add(name, row, provider, v, r, n);

            var guid = Guid.NewGuid();
            Add("bool", typeof(MxBool), typeof(bool), true, false, true);
            Add("byte", typeof(MxByte), typeof(byte), (byte)200, (byte)255, (byte)7);
            Add("byte from a short (Npgsql)", typeof(MxByte), typeof(short), (short)200, (short)255, (short)7);
            Add("short", typeof(MxShort), typeof(short), (short)-5, short.MaxValue, short.MinValue);
            Add("int", typeof(MxInt), typeof(int), 42, -7, int.MaxValue);
            Add("long", typeof(MxLong), typeof(long), long.MaxValue, long.MinValue, 5_000_000_000L);
            Add("float", typeof(MxFloat), typeof(float), 1.5f, 3.4028235E+38f, -0.25f);
            Add("float from a double (MySQL)", typeof(MxFloat), typeof(double), 1.5d, 2.25d, -0.25d);
            Add("double", typeof(MxDouble), typeof(double), 2.25d, double.MaxValue, 0.1d);
            Add("decimal", typeof(MxDecimal), typeof(decimal), 12.34m, -9999999999999999.99m, 0.01m);
            Add("Guid", typeof(MxGuid), typeof(Guid), guid, guid, guid);
            Add("string", typeof(MxString), typeof(string), "hello", "café", "x");
            Add("byte[]", typeof(MxBytes), typeof(byte[]), new byte[] { 1, 2, 3 }, new byte[] { 0, 255 }, new byte[] { 9 });
            Add("DateTime", typeof(MxDateTime), typeof(DateTime), new DateTime(2026, 9, 27, 13, 14, 15), DateTime.MinValue, DateTime.MaxValue);
            Add("DateTimeOffset", typeof(MxDateTimeOffset), typeof(DateTimeOffset), new DateTimeOffset(2026, 9, 27, 13, 14, 15, TimeSpan.FromMinutes(330)), DateTimeOffset.MinValue, DateTimeOffset.UnixEpoch);
            Add("DateTimeOffset from a DateTime (Npgsql, MySqlConnector)", typeof(MxDateTimeOffset), typeof(DateTime),
                new DateTime(2026, 9, 27, 13, 14, 15, DateTimeKind.Utc), new DateTime(2026, 9, 27, 13, 14, 15, DateTimeKind.Unspecified), new DateTime(2026, 9, 27, 13, 14, 15, DateTimeKind.Local));
            Add("DateOnly from a DateTime (SqlClient)", typeof(MxDateOnly), typeof(DateTime), new DateTime(2026, 9, 27), new DateTime(1, 1, 1), new DateTime(9999, 12, 31));
            Add("DateOnly", typeof(MxDateOnly), typeof(DateOnly), new DateOnly(2026, 9, 27), DateOnly.MinValue, DateOnly.MaxValue);
            Add("TimeOnly from a TimeSpan (SqlClient)", typeof(MxTimeOnly), typeof(TimeSpan), new TimeSpan(13, 14, 15), TimeSpan.Zero, TimeSpan.FromHours(23));
            Add("TimeOnly", typeof(MxTimeOnly), typeof(TimeOnly), new TimeOnly(13, 14, 15), TimeOnly.MinValue, TimeOnly.MaxValue);
            Add("TimeSpan", typeof(MxTimeSpan), typeof(TimeSpan), new TimeSpan(13, 14, 15), TimeSpan.Zero, TimeSpan.FromHours(23));
            Add("char from a string (SqlClient)", typeof(MxChar), typeof(string), "Z", "", "k");
            Add("char", typeof(MxChar), typeof(char), 'Z', 'a', 'k');
            Add("enum", typeof(MxKind), typeof(int), 1, 1000, 0);
            return data;
        }

        [Theory]
        [MemberData(nameof(MatrixCases))]
        public void Both_readers_read_the_same_values(string name, Type row, Type provider, object? v, object? r, object? n)
            => AssertSameOutcome(name, row, Matrix(provider, v, r, n));

        [Theory]
        [MemberData(nameof(MatrixCases))]
        public void Both_readers_read_a_database_null_the_same_way(string name, Type row, Type provider, object? v, object? r, object? n)
        {
            _ = v;
            _ = n;
            AssertSameOutcome(name, row, Matrix(provider, null, r, null));
        }

        [Theory]
        [MemberData(nameof(MatrixCases))]
        public void Both_readers_refuse_a_null_in_a_required_column_the_same_way(string name, Type row, Type provider, object? v, object? r, object? n)
        {
            _ = r;
            var outcomes = AssertSameOutcome(name, row, Matrix(provider, v, null, n));
            Assert.NotNull(outcomes.Generated.Error);
        }

        [Fact]
        public void Both_readers_refuse_a_byte_that_does_not_fit()
        {
            var outcomes = AssertSameOutcome("byte overflow", typeof(MxByte), Matrix(typeof(short), (short)300, (short)1, (short)1));
            Assert.IsType<OverflowException>(outcomes.Generated.Error);
        }

        [Fact]
        public void Both_readers_refuse_a_value_of_another_type()
        {
            var outcomes = AssertSameOutcome("long from an int", typeof(MxLong), Matrix(typeof(int), 1, 2, 3));
            Assert.IsType<InvalidCastException>(outcomes.Generated.Error);
        }

        [Fact]
        public void Both_readers_read_the_scalars_of_a_required_row()
        {
            var table = new DataTable();
            foreach (var (column, type) in new[] { ("Id", typeof(string)), ("Flag", typeof(bool)), ("Small", typeof(short)), ("Count", typeof(int)), ("Big", typeof(long)), ("Price", typeof(decimal)), ("Rate", typeof(float)), ("Ratio", typeof(double)), ("Ref", typeof(Guid)), ("Stamp", typeof(DateTime)), ("Kind", typeof(int)), ("Moment", typeof(DateTimeOffset)), ("Payload", typeof(byte[])), ("Elapsed", typeof(TimeSpan)) })
                table.Columns.Add(column, type);
            table.Rows.Add("a", true, (short)7, 42, 9_000_000_000L, 12.34m, 1.5f, 2.25d, Guid.NewGuid(), DateTime.UtcNow, 1, DateTimeOffset.Now, new byte[] { 1, 2 }, TimeSpan.FromMinutes(3));

            AssertSameOutcome("required scalars", typeof(RequiredScalarsRow), table);
        }

        [Fact]
        public void Both_readers_read_optional_columns_full_and_empty()
        {
            var table = new DataTable();
            foreach (var (column, type) in new[] { ("Id", typeof(string)), ("Name", typeof(string)), ("Count", typeof(int)), ("MaybeCount", typeof(int)), ("MaybeRef", typeof(Guid)), ("MaybeWhen", typeof(DateTime)), ("MaybeMoment", typeof(DateTimeOffset)), ("MaybeFlag", typeof(bool)), ("Kind", typeof(int)), ("Payload", typeof(byte[])) })
                table.Columns.Add(column, type);
            table.Rows.Add("full", "n", 5, 6, Guid.NewGuid(), DateTime.UtcNow, DateTimeOffset.UtcNow, true, 1, new byte[] { 9 });
            AssertSameOutcome("optional, full", typeof(OptionalRow), table);

            table.Rows.Clear();
            table.Rows.Add("empty", DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value);
            AssertSameOutcome("optional, empty", typeof(OptionalRow), table);
        }

        [Theory]
        [InlineData("{\"Label\":\"hello\",\"Size\":3}", "[\"x\",\"y\"]")]
        [InlineData(null, null)]
        [InlineData("null", "null")]
        public void Both_readers_read_json_columns(string? details, string? tags)
        {
            var table = new DataTable();
            table.Columns.Add("Id", typeof(string));
            table.Columns.Add("Details", typeof(string));
            table.Columns.Add("Tags", typeof(string));
            table.Rows.Add("a", (object?)details ?? DBNull.Value, (object?)tags ?? DBNull.Value);

            AssertSameOutcome("json", typeof(JsonRow), table);
        }

        [Theory]
        [InlineData(1L)]
        [InlineData(null)]
        public void Both_readers_read_nullable_and_long_based_enums(long? value)
        {
            var table = new DataTable();
            table.Columns.Add("Id", typeof(string));
            table.Columns.Add("MaybeKind", typeof(int));
            table.Rows.Add("a", value is null ? DBNull.Value : (int)value.Value);
            AssertSameOutcome("nullable enum", typeof(NullableEnumRow), table);

            var wide = new DataTable();
            wide.Columns.Add("Id", typeof(int));
            wide.Columns.Add("Plain", typeof(int));
            wide.Columns.Add("Strict", typeof(int));
            wide.Columns.Add("Maybe", typeof(int));
            wide.Rows.Add(1, value is null ? DBNull.Value : 2, 3, value is null ? DBNull.Value : 4);
            AssertSameOutcome("long-based enum", typeof(WideEnumRow), wide);
        }

        [Fact]
        public void Both_readers_read_a_struct()
        {
            var table = new DataTable();
            table.Columns.Add("Id", typeof(int));
            table.Columns.Add("Label", typeof(string));
            table.Rows.Add(5, "struct");

            AssertSameOutcome("struct", typeof(StructRow), table);
        }

        [Fact]
        public void Both_readers_fail_on_a_missing_column_with_the_column_name()
        {
            var table = new DataTable();
            table.Columns.Add("Id", typeof(int));
            table.Rows.Add(5);

            var outcomes = AssertSameOutcome("missing column", typeof(StructRow), table);
            Assert.Contains("Label", outcomes.Generated.Error!.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void The_row_reader_exposes_the_columns_it_looks_up()
        {
            var reader = DbReaderExtensions.GetRowReader<StructRow>(Describe(typeof(StructRow)));

            Assert.True(reader.IsGenerated);
            Assert.Equal(["Id", "Label"], reader.ColumnNames.Order(StringComparer.Ordinal));
            Assert.Same(reader, DbReaderExtensions.GetRowReader<StructRow>(Describe(typeof(StructRow))));
        }

        [Fact]
        public void A_generated_reader_built_from_another_mapping_is_not_used()
        {
            //What a reader generated against an older version of the type would register.
            GeneratedDbReaders.Register("1|Id=Id:S", ["Id"], (_, _, _) => new StaleShapeRow { Label = "stale" });

            var reader = DbReaderExtensions.GetRowReader<StaleShapeRow>(Describe(typeof(StaleShapeRow)));

            Assert.False(reader.IsGenerated);
        }

        [Fact]
        public void A_registered_reader_with_the_mapping_of_the_type_is_used()
        {
            var descriptor = Describe(typeof(RegisteredRow));
            GeneratedDbReaders.Register(RuntimeRowReader.Shape(descriptor), ["Id"], (_, _, _) => new RegisteredRow { Label = "registered" });

            var reader = DbReaderExtensions.GetRowReader<RegisteredRow>(descriptor);
            var table = new DataTable();
            table.Columns.Add("Id", typeof(int));
            table.Rows.Add(1);
            using var data = table.CreateDataReader();
            var ordinals = reader.GetOrdinals(data);
            data.Read();

            Assert.True(reader.IsGenerated);
            Assert.Equal("registered", reader.Read(data, ordinals).Label);
        }

        [Fact]
        public void A_type_without_a_public_parameterless_constructor_is_refused_by_name()
        {
            var ex = Assert.Throws<DatabaseException>(() => DbReaderExtensions.GetRowReader<NoConstructorRow>(Describe(typeof(NoConstructorRow))));

            Assert.Contains("NoConstructorRow", ex.Message, StringComparison.Ordinal);
            Assert.Contains("parameterless constructor", ex.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void A_static_property_is_refused_by_name()
        {
            var ex = Assert.Throws<DatabaseException>(() => DbReaderExtensions.GetRowReader<StaticPropertyRow>(Describe(typeof(StaticPropertyRow))));

            Assert.Contains("StaticPropertyRow.Shared", ex.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void An_indexer_is_refused_by_name()
        {
            var ex = Assert.Throws<DatabaseException>(() => DbReaderExtensions.GetRowReader<IndexerRow>(Describe(typeof(IndexerRow))));

            Assert.Contains("IndexerRow.Item", ex.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void An_entity_the_generator_does_not_see_is_read_by_the_runtime_reader()
        {
            var table = new DataTable();
            table.Columns.Add("Id", typeof(int));
            table.Columns.Add("Label", typeof(string));
            table.Rows.Add(3, "hidden");

            var reader = DbReaderExtensions.GetRowReader<HiddenRow>(Describe(typeof(HiddenRow)));
            using var data = table.CreateDataReader();
            var ordinals = reader.GetOrdinals(data);
            data.Read();
            var row = reader.Read(data, ordinals);

            Assert.False(reader.IsGenerated);
            Assert.Equal(3, row.Id);
            Assert.Equal("hidden", row.Label);
        }

        //A private nested type: the generator only writes readers for types it can name.
        private sealed class HiddenRow
        {
            public int Id { get; set; }

            public string? Label { get; set; }
        }

        private sealed class StaleShapeRow
        {
            public int Id { get; set; }

            public string? Label { get; set; }
        }

        private sealed class RegisteredRow
        {
            public int Id { get; set; }

            [Ignore]
            public string? Label { get; set; }
        }

        internal sealed record Outcome(object? Value, Exception? Error);

        internal sealed record Outcomes(Outcome Generated, Outcome Runtime);

        private static Outcomes AssertSameOutcome(string name, Type row, DataTable table)
        {
            var method = typeof(RowReaderParityTests).GetMethod(nameof(ReadThroughBoth), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(row);
            var outcomes = (Outcomes)method.Invoke(null, [table])!;

            if (outcomes.Generated.Error is not null || outcomes.Runtime.Error is not null)
            {
                Assert.True(outcomes.Generated.Error is not null && outcomes.Runtime.Error is not null,
                    $"{name}: generated {Show(outcomes.Generated)}, runtime {Show(outcomes.Runtime)}");
                Assert.Equal(outcomes.Generated.Error!.GetType(), outcomes.Runtime.Error!.GetType());
                Assert.Equal(outcomes.Generated.Error.Message, outcomes.Runtime.Error.Message);
                return outcomes;
            }

            foreach (var property in row.GetProperties())
            {
                var generated = property.GetValue(outcomes.Generated.Value);
                var runtime = property.GetValue(outcomes.Runtime.Value);
                Assert.True(Same(generated, runtime), $"{name}: {row.Name}.{property.Name} is '{generated}' generated and '{runtime}' at run time");
            }
            return outcomes;

            static string Show(Outcome o) => o.Error is null ? "read a value" : $"threw {o.Error.GetType().Name}: {o.Error.Message}";
        }

        private static Outcomes ReadThroughBoth<T>(DataTable table)
        {
            var descriptor = Describe(typeof(T));

            var generated = DbReaderExtensions.GetRowReader<T>(descriptor);
            Assert.True(generated.IsGenerated, $"{typeof(T).Name} has no generated reader");
            var runtime = RuntimeRowReader.Create<T>(descriptor);
            Assert.False(runtime.IsGenerated);

            return new Outcomes(ReadOne(generated, table), ReadOne(runtime, table));
        }

        private static Outcome ReadOne<T>(DbRowReader<T> reader, DataTable table)
        {
            using var data = table.CreateDataReader();
            try
            {
                var ordinals = reader.GetOrdinals(data);
                Assert.True(data.Read());
                return new Outcome(reader.Read(data, ordinals), null);
            }
#pragma warning disable CA1031 // The exception is the outcome under comparison.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                return new Outcome(null, ex);
            }
        }

        private static bool Same(object? a, object? b) => (a, b) switch
        {
            (DateTimeOffset x, DateTimeOffset y) => x.Equals(y) && x.Offset == y.Offset,
            (DateTime x, DateTime y) => x == y && x.Kind == y.Kind,
            (byte[] x, byte[] y) => x.SequenceEqual(y),
            (null, null) => true,
            (null, _) or (_, null) => false,
            _ when a.GetType().IsPrimitive || a is string or decimal or Guid or Enum || a.GetType().IsValueType => Equals(a, b),
            _ => JsonSerializer.Serialize(a) == JsonSerializer.Serialize(b)
        };
    }

    public enum WideKind : long
    {
        Zero = 0,
        Two = 2,
        Three = 3,
        Four = 4
    }

    [Table("ParityWideEnum")]
    public sealed class WideEnumRow
    {
        [Column(Key = KeyType.Key)]
        public int Id { get; set; }

        public WideKind Plain { get; set; }

        [Column(Required = true)]
        public WideKind Strict { get; set; }

        public WideKind? Maybe { get; set; }
    }

    //[Table] is for classes only; the [Column] is what makes the generator see this struct.
    public struct StructRow
    {
        public int Id { get; set; }

        [Column(Length = 20)]
        public string? Label { get; set; }
    }

    [Table("ParityNoConstructor")]
    public sealed class NoConstructorRow(int id)
    {
        public int Id { get; set; } = id;
    }

    [Table("ParityStaticProperty")]
    public sealed class StaticPropertyRow
    {
        public int Id { get; set; }

        public static string? Shared { get; set; }
    }

    [Table("ParityIndexer")]
    public sealed class IndexerRow
    {
#pragma warning disable CA1822 // Instance members by design: the indexer is what the test is about.
        public int Id { get; set; }

        public int this[int index]
        {
            get => index;
            set { }
        }
#pragma warning restore CA1822
    }
}
