using System.Data;
using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Descriptors;
using cl2j.Database.Domain;
using cl2j.Database.Helpers;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     The run-time reader of a handled column: the stored value is read as a property of the
    ///     stored type would be, then handed to the handler. The entities here are private or generic,
    ///     so that no generated reader exists for them.
    /// </summary>
    public class TypeHandlerReaderTests
    {
        private static T ReadRow<T>(DbRowReader<T> reader, DataTable table, int row = 0)
        {
            using var data = table.CreateDataReader();
            var ordinals = reader.GetOrdinals(data);
            for (var i = 0; i <= row; ++i)
                Assert.True(data.Read());
            return reader.Read(data, ordinals);
        }

        private static DataTable Table(Type type, string[] columns, params object?[][] rows)
        {
            var table = new DataTable();
            foreach (var column in columns)
                table.Columns.Add(column, type);
            foreach (var row in rows)
                table.Rows.Add([.. row.Select(v => v ?? DBNull.Value)]);
            return table;
        }

        private static DbRowReader<T> Reader<T>(ICommandBuilder builder)
            => DbReaderExtensions.GetRowReader<T>(TableDescriptorFactory.Create(typeof(T), builder.DatabaseFormatter));

        public static TheoryData<object, object> StoredValues => new()
        {
            //The stored value, and what a provider may hand back for it.
            { true, true },
            { (byte)7, (short)7 },
            { (short)8, (short)8 },
            { 9, 9 },
            { 10L, 10L },
            { 1.5f, 1.5d },
            { 2.5d, 2.5d },
            { 3.5m, 3.5m },
            { Guid.Parse("6c0f1d7e-27a4-4a43-9f5e-9b1b0f2f4c11"), Guid.Parse("6c0f1d7e-27a4-4a43-9f5e-9b1b0f2f4c11") },
            { "text", "text" },
            { 'c', "c" },
            { new byte[] { 1, 2 }, new byte[] { 1, 2 } },
            { new DateTime(2026, 1, 2, 3, 4, 5), new DateTime(2026, 1, 2, 3, 4, 5) },
            { new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), new DateTime(2026, 1, 2, 3, 4, 5) },
            { new DateOnly(2026, 1, 2), new DateTime(2026, 1, 2) },
            { new TimeOnly(3, 4, 5), new TimeSpan(3, 4, 5) },
            { new TimeSpan(1, 2, 3), new TimeSpan(1, 2, 3) },
            { Priority.High, 2 },
            { Wide.Big, 7 },
        };

        [Theory]
        [MemberData(nameof(StoredValues))]
        public void Every_stored_type_is_read_and_handed_to_the_handler(object stored, object provided)
        {
            var method = typeof(TypeHandlerReaderTests).GetMethod(nameof(Reads), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
            method.MakeGenericMethod(stored.GetType()).Invoke(null, [stored, provided]);
        }

        private static void Reads<TStored>(TStored stored, object provided)
        {
            var builder = TypeHandlerHarness.SqlServer(b => b
                .AddTypeHandler<Wrap<TStored>, TStored>(w => w.Value, v => new Wrap<TStored>(v))
                .AddTypeHandler<Box<TStored>, TStored>(x => x.Value, v => new Box<TStored>(v)));
            var reader = Reader<WrapRow<TStored>>(builder);
            string[] columns = ["Needed", "Optional", "Maybe", "Boxed"];
            var table = Table(provided.GetType(), columns,
                [provided, provided, provided, provided],
                [provided, null, null, null],
                [null, provided, provided, provided]);

            var filled = ReadRow(reader, table);
            Assert.Equal(stored, filled.Needed.Value);
            Assert.Equal(stored, filled.Optional.Value);
            Assert.Equal(stored, filled.Maybe!.Value.Value);
            Assert.Equal(stored, filled.Boxed!.Value);

            //A NULL in an optional column never reaches the handler.
            var empty = ReadRow(reader, table, 1);
            Assert.Equal(default, empty.Optional);
            Assert.Null(empty.Maybe);
            Assert.Null(empty.Boxed);

            //A NULL in a required column fails as it does for a property of the stored type.
            var plain = Reader<PlainRow<TStored>>(builder);
            var plainTable = Table(provided.GetType(), ["Needed"], [(object?)null]);
            var expected = Record.Exception(() => ReadRow(plain, plainTable));
            var actual = Record.Exception(() => ReadRow(reader, table, 2));

            Assert.NotNull(expected);
            Assert.NotNull(actual);
            Assert.Equal(expected.GetType(), actual.GetType());
            Assert.Equal(expected.Message, actual.Message);
        }

        [Fact]
        public void An_enum_property_with_a_handler_is_read_from_its_stored_type()
        {
            var builder = TypeHandlerHarness.SqlServer();
            var reader = Reader<PriorityRow>(builder);
            var table = Table(typeof(string), ["Needed", "Optional", "Maybe"],
                ["High", "Normal", "Low"],
                ["Low", null, null]);

            var filled = ReadRow(reader, table);
            Assert.Equal((Priority.High, Priority.Normal, Priority.Low), (filled.Needed, filled.Optional, filled.Maybe!.Value));

            var empty = ReadRow(reader, table, 1);
            Assert.Equal(default, empty.Optional);
            Assert.Null(empty.Maybe);
        }

        [Fact]
        public void The_shape_marks_an_enum_column_with_a_handler()
        {
            var handled = RuntimeRowReader.Shape(TableDescriptorFactory.Create(typeof(PriorityRow), TypeHandlerHarness.SqlServer().DatabaseFormatter));
            var plain = RuntimeRowReader.Shape(TableDescriptorFactory.Create(typeof(PriorityRow), TypeHandlerHarness.SqlServer(_ => { }).DatabaseFormatter));

            Assert.Equal("1|Maybe=Maybe:H|Needed=Needed:H|Optional=Optional:H", handled);
            Assert.Equal("1|Maybe=Maybe:O|Needed=Needed:S|Optional=Optional:O", plain);
        }

        [Fact]
        public void Each_database_reads_through_its_own_handler()
        {
            var plain = TypeHandlerHarness.SqlServer(_ => { });
            var upper = TypeHandlerHarness.SqlServer(b => b.AddTypeHandler<Priority, string>(p => p.ToString(), s => Enum.Parse<Priority>(s)));
            var reversed = TypeHandlerHarness.SqlServer(b => b.AddTypeHandler<Priority, string>(p => p.ToString(), _ => Priority.Low));

            //The database without a handler goes first: its reader must not serve the others.
            var fromInt = ReadRow(Reader<SharedRow>(plain), Table(typeof(int), ["Value"], [2]));
            var parsed = ReadRow(Reader<SharedRow>(upper), Table(typeof(string), ["Value"], ["High"]));
            var overridden = ReadRow(Reader<SharedRow>(reversed), Table(typeof(string), ["Value"], ["High"]));

            Assert.Equal(Priority.High, fromInt.Value);
            Assert.Equal(Priority.High, parsed.Value);
            Assert.Equal(Priority.Low, overridden.Value);
            Assert.Same(Reader<SharedRow>(upper), Reader<SharedRow>(upper));
            Assert.Same(Reader<SharedRow>(plain), Reader<SharedRow>(plain));
        }

        [Fact]
        public void What_a_handler_throws_while_reading_reaches_the_caller_as_it_is()
        {
            var failure = new InvalidTimeZoneException("handler");
            var builder = TypeHandlerHarness.SqlServer(b => b.AddTypeHandler<Priority, string>(p => p.ToString(), _ => throw failure));
            var reader = Reader<SharedRow>(builder);
            var table = Table(typeof(string), ["Value"], ["High"]);

            Assert.Same(failure, Assert.Throws<InvalidTimeZoneException>(() => ReadRow(reader, table)));
        }

        //What a generated reader calls when the database it reads for has no handler for the type.
        [Fact]
        public void Without_a_handler_the_value_is_cast_as_before()
        {
            var text = new[] { "a" };
            var table = new DataTable();
            table.Columns.Add("Tags", typeof(string[]));
            table.Columns.Add("Number", typeof(int));
            table.Rows.Add(text, 4);
            table.Rows.Add(DBNull.Value, DBNull.Value);
            using var data = table.CreateDataReader();

            Assert.True(data.Read());
            Assert.Same(text, DbReaderValues.Handled<string[]>(data, 0, null, strict: true));
            Assert.Same(text, DbReaderValues.Handled<string[]>(data, 0, null, strict: false));
            Assert.Equal(4, DbReaderValues.HandledNullable<int>(data, 1, null, strict: true));
            Assert.Equal(4, DbReaderValues.HandledNullable<int>(data, 1, null, strict: false));

            Assert.True(data.Read());
            Assert.Null(DbReaderValues.Handled<string[]>(data, 0, null, strict: false));
            Assert.Null(DbReaderValues.HandledNullable<int>(data, 1, null, strict: false));
            Assert.Throws<InvalidCastException>(() => DbReaderValues.Handled<string[]>(data, 0, null, strict: true));
            Assert.Throws<InvalidCastException>(() => DbReaderValues.HandledNullable<int>(data, 1, null, strict: true));
        }

        internal enum Wide : long { Small = 1, Big = 7 }

        private readonly record struct Wrap<TStored>(TStored Value);

        private sealed record Box<TStored>(TStored Value);

        private sealed class WrapRow<TStored>
        {
            [Column(Required = true)]
            public Wrap<TStored> Needed { get; set; }

            public Wrap<TStored> Optional { get; set; }

            public Wrap<TStored>? Maybe { get; set; }

            public Box<TStored>? Boxed { get; set; }
        }

        private sealed class PlainRow<TStored>
        {
            [Column(Required = true)]
            public TStored Needed { get; set; } = default!;
        }

        private sealed class PriorityRow
        {
            [Column(Required = true)]
            public Priority Needed { get; set; }

            public Priority Optional { get; set; }

            public Priority? Maybe { get; set; }
        }

        private sealed class SharedRow
        {
            public Priority Value { get; set; }
        }
    }
}
