using System.Data;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Descriptors;
using cl2j.Database.Domain;
using cl2j.Database.Helpers;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     The generated reader of an entity with handled columns reads what the run-time one reads,
    ///     for a database that has handlers and for one that has none.
    /// </summary>
    public class TypeHandlerGeneratedReaderTests
    {
        private static readonly string[] Tags = ["a", "b"];

        private static TableDescriptor Describe<T>(ICommandBuilder builder)
            => TableDescriptorFactory.Create(typeof(T), builder.DatabaseFormatter);

        private static (T? Row, Type? Error) Read<T>(DbRowReader<T> reader, DataTable table, int row)
        {
            using var data = table.CreateDataReader();
            var ordinals = reader.GetOrdinals(data);
            for (var i = 0; i <= row; ++i)
                Assert.True(data.Read());

            T? read = default;
            var error = Record.Exception(() => read = reader.Read(data, ordinals));
            return (read, error?.GetType());
        }

        private static object?[] Values(Mailbox? row)
            => row is null ? [] : [row.Id, row.Email, row.Backup, row.Total, row.Discount, row.Parent, row.Tags];

        //Reads every row through both readers and returns what they agreed on.
        private static List<(object?[] Values, Type? Error)> ReadThroughBoth(ICommandBuilder builder, DataTable table)
        {
            var descriptor = Describe<Mailbox>(builder);
            var generated = DbReaderExtensions.GetRowReader<Mailbox>(descriptor);
            var runtime = RuntimeRowReader.Create<Mailbox>(descriptor);
            Assert.True(generated.IsGenerated);
            Assert.False(runtime.IsGenerated);

            var rows = new List<(object?[], Type?)>();
            for (var i = 0; i < table.Rows.Count; ++i)
            {
                var (row, error) = Read(generated, table, i);
                var (expected, expectedError) = Read(runtime, table, i);
                Assert.Equal(expectedError, error);
                Assert.Equal(Values(expected), Values(row));
                rows.Add((Values(row), error));
            }
            return rows;
        }

        private static DataTable Mailboxes(Type id, Type email, Type money)
        {
            var table = new DataTable();
            table.Columns.Add("Id", id);
            table.Columns.Add("Email", email);
            table.Columns.Add("Backup", email);
            table.Columns.Add("Total", money);
            table.Columns.Add("Discount", money);
            table.Columns.Add("Parent", id);
            table.Columns.Add("Tags", typeof(string[]));
            return table;
        }

        [Fact]
        public void A_handled_built_in_column_is_never_read_by_the_generated_reader()
        {
            var plain = TypeHandlerHarness.SqlServer(_ => { });
            var handling = TypeHandlerHarness.SqlServer(b => b.AddTypeHandler<bool, string>(v => v ? "Y" : "N", s => s == "Y"));
            var table = new DataTable();
            table.Columns.Add("Id", typeof(int));
            table.Columns.Add("Active", typeof(string));
            table.Columns.Add("Archived", typeof(string));
            table.Columns.Add("Label", typeof(string));
            table.Rows.Add(1, "Y", DBNull.Value, "x");

            Assert.True(DbReaderExtensions.GetRowReader<Toggle>(Describe<Toggle>(plain)).IsGenerated);
            var descriptor = Describe<Toggle>(handling);
            Assert.Equal("1|Active=Active:H|Archived=Archived:H|Id=Id:S|Label=Label:O", RuntimeRowReader.Shape(descriptor));
            var reader = DbReaderExtensions.GetRowReader<Toggle>(descriptor);
            Assert.False(reader.IsGenerated);
            var (row, error) = Read(reader, table, 0);
            Assert.Null(error);
            Assert.Equal((1, true, (bool?)null, "x"), (row!.Id, row.Active, row.Archived, row.Label));
        }

        [Fact]
        public void Both_readers_read_a_handled_entity_alike()
        {
            var table = Mailboxes(typeof(int), typeof(string), typeof(decimal));
            table.Rows.Add(1, "a@b.c", "d@e.f", 2.5m, 0.5m, 9, Tags);
            table.Rows.Add(2, "a@b.c", DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value);
            table.Rows.Add(3, DBNull.Value, DBNull.Value, 1m, DBNull.Value, DBNull.Value, DBNull.Value);
            table.Rows.Add(DBNull.Value, "a@b.c", DBNull.Value, 1m, DBNull.Value, DBNull.Value, DBNull.Value);

            var rows = ReadThroughBoth(TypeHandlerHarness.SqlServer(), table);

            Assert.Equal([new OrderId(1), new Email("a@b.c"), new Email("d@e.f"), new Money(2.5m), new Money(0.5m), new OrderId(9), Tags], rows[0].Values);
            Assert.Equal([new OrderId(2), new Email("a@b.c"), null, default(Money), null, null, null], rows[1].Values);
            //A NULL in a required or key column fails, in both.
            Assert.NotNull(rows[2].Error);
            Assert.NotNull(rows[3].Error);
        }

        [Fact]
        public void Both_readers_cast_for_a_database_without_handlers()
        {
            var table = Mailboxes(typeof(OrderId), typeof(Email), typeof(Money));
            table.Rows.Add(new OrderId(1), new Email("a@b.c"), new Email("d@e.f"), new Money(2.5m), new Money(0.5m), new OrderId(9), Tags);
            table.Rows.Add(new OrderId(2), new Email("a@b.c"), DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value);
            table.Rows.Add(new OrderId(3), DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value);

            var rows = ReadThroughBoth(TypeHandlerHarness.SqlServer(_ => { }), table);

            Assert.Equal([new OrderId(1), new Email("a@b.c"), new Email("d@e.f"), new Money(2.5m), new Money(0.5m), new OrderId(9), Tags], rows[0].Values);
            Assert.Equal([new OrderId(2), new Email("a@b.c"), null, default(Money), null, null, null], rows[1].Values);
            Assert.Equal(typeof(InvalidCastException), rows[2].Error);
        }

        [Fact]
        public void Each_database_gives_the_generated_reader_its_own_handlers()
        {
            var table = Mailboxes(typeof(int), typeof(string), typeof(decimal));
            table.Rows.Add(1, "a@b.c", DBNull.Value, 1m, DBNull.Value, DBNull.Value, DBNull.Value);
            var tagged = TypeHandlerHarness.SqlServer(b => b
                .AddTypeHandler<Email, string>(e => e.Address, s => new Email("tagged:" + s))
                .AddTypeHandler(new MoneyHandler())
                .AddTypeHandler(new OrderIdHandler()));

            var first = ReadThroughBoth(TypeHandlerHarness.SqlServer(), table);
            var second = ReadThroughBoth(tagged, table);

            Assert.Equal(new Email("a@b.c"), first[0].Values[1]);
            Assert.Equal(new Email("tagged:a@b.c"), second[0].Values[1]);
        }

        [Fact]
        public void An_enum_with_a_handler_keeps_the_generated_reader_away()
        {
            Assert.False(DbReaderExtensions.GetRowReader<Contact>(Describe<Contact>(TypeHandlerHarness.SqlServer())).IsGenerated);
            Assert.True(DbReaderExtensions.GetRowReader<Contact>(Describe<Contact>(TypeHandlerHarness.SqlServer(_ => { }))).IsGenerated);
        }

        //The ordinals follow the reader's own column list, which need not be the descriptor's.
        [Fact]
        public void The_handlers_are_given_in_the_order_of_the_ordinals()
        {
            var descriptor = Describe<AlignedRow>(TypeHandlerHarness.SqlServer());
            object?[]? given = null;
            GeneratedDbReaders.Register(RuntimeRowReader.Shape(descriptor), ["Second", "Plain", "First"], (_, _, handlers) =>
            {
                given = handlers;
                return new AlignedRow();
            });
            var table = new DataTable();
            table.Columns.Add("First", typeof(string));
            table.Columns.Add("Second", typeof(decimal));
            table.Columns.Add("Plain", typeof(int));
            table.Rows.Add("a", 1m, 2);

            Read(DbReaderExtensions.GetRowReader<AlignedRow>(descriptor), table, 0);

            Assert.NotNull(given);
            Assert.Equal([typeof(Money), null, typeof(Email)], given.Select(h => ((TypeHandlers.TypeHandler?)h)?.ClrType));
        }

        //Private, so that the generator writes no reader and the test registers its own.
        private sealed class AlignedRow
        {
            public Email? First { get; set; }

            public Money Second { get; set; }

            public int Plain { get; set; }
        }
    }
}
