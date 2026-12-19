using System.Collections;
using System.Data;
using System.Data.Common;
using System.Globalization;
using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Descriptors;
using cl2j.Database.Domain;
using cl2j.Database.Helpers;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     The reader a bulk insert hands to its provider: one column per written column, the values
    ///     a <see cref="DataTable"/> of those columns would have stored, and the source read one item
    ///     at a time.
    /// </summary>
    public class EntityDataReaderTests
    {
        private enum Colour
        {
            None,
            Red,
        }

        private enum Flags : byte
        {
            None,
            On,
        }

        //Stored types a handler may declare that are not the type of what it returns.
        private sealed record Loose(object Value);

        private sealed record Comparable(int Value);

        private sealed class Kinds
        {
            public int Int { get; set; }
            public long Long { get; set; }
            public short Short { get; set; }
            public byte Byte { get; set; }
            public bool Flag { get; set; }

            [Column(Length = 18, Decimals = 2)]
            public decimal Amount { get; set; }

            public double Ratio { get; set; }
            public float Single { get; set; }
            public Guid Token { get; set; }
            public string? Text { get; set; }
            public byte[]? Blob { get; set; }
            public char Letter { get; set; }
            public DateTime Moment { get; set; }
            public DateTime? MaybeMoment { get; set; }
            public DateTimeOffset Stamp { get; set; }
            public DateTimeOffset? MaybeStamp { get; set; }

            [Column(Default = "CURRENT_TIMESTAMP")]
            public DateTimeOffset? DefaultedStamp { get; set; }

            public DateOnly Day { get; set; }
            public TimeOnly Time { get; set; }
            public TimeSpan Span { get; set; }
            public Colour Colour { get; set; }
            public Colour? MaybeColour { get; set; }
            public Flags Flags { get; set; }
            public int? MaybeInt { get; set; }

            [Column(Json = true)]
            public List<int>? Tags { get; set; }

            public Loose? Anything { get; set; }
            public Comparable? Ordered { get; set; }
        }

        private static Kinds Full(DateTimeKind kind) => new()
        {
            Int = -5,
            Long = long.MaxValue,
            Short = 7,
            Byte = 200,
            Flag = true,
            Amount = 12.50m,
            Ratio = 1.5,
            Single = 2.5f,
            Token = new Guid("11111111-2222-3333-4444-555555555555"),
            Text = "text",
            Blob = [1, 2, 3],
            Letter = 'x',
            Moment = new DateTime(2026, 3, 4, 5, 6, 7, 8, kind),
            MaybeMoment = new DateTime(2026, 3, 4, 5, 6, 7, 8, kind),
            Stamp = new DateTimeOffset(2026, 9, 27, 13, 14, 15, TimeSpan.FromMinutes(330)),
            MaybeStamp = new DateTimeOffset(2026, 9, 27, 13, 14, 15, TimeSpan.FromHours(-4)),
            DefaultedStamp = DateTimeOffset.UnixEpoch,
            Day = new DateOnly(2026, 1, 2),
            Time = new TimeOnly(3, 4, 5),
            Span = TimeSpan.FromMinutes(90),
            Colour = Colour.Red,
            MaybeColour = Colour.Red,
            Flags = Flags.On,
            MaybeInt = 9,
            Tags = [1, 2],
            Anything = new Loose(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)),
            Ordered = new Comparable(4),
        };

        private static IReadOnlyList<ColumnDescriptor> KindColumns()
        {
            var builder = TypeHandlerHarness.SqlServer(b => b
                .AddTypeHandler<Loose, object>(loose => loose.Value, value => new Loose(value))
                .AddTypeHandler<Comparable, IComparable>(comparable => comparable.Value, value => new Comparable((int)value)));

            return TableDescriptorFactory.Create(typeof(Kinds), builder.DatabaseFormatter).Columns;
        }

        private static IReadOnlyList<ColumnDescriptor> ContactColumns()
            => TableDescriptorFactory.Create(typeof(Contact), TypeHandlerHarness.SqlServer().DatabaseFormatter).Columns;

        //The value with everything Equals leaves out: its type, the kind of a date, the offset, the scale.
        private static string Exactly(object value) => value.GetType().FullName + " " + value switch
        {
            DateTime moment => $"{moment:O} {moment.Kind}",
            DateTimeOffset stamp => stamp.ToString("O"),
            byte[] bytes => Convert.ToHexString(bytes),
            DBNull => "null",
            _ => Convert.ToString(value, CultureInfo.InvariantCulture),
        };

        private static void AssertSameAsADataTable<T>(IReadOnlyList<ColumnDescriptor> columns, params T[] items)
        {
            var table = StoredTable.Create(items, "T", columns);
            using var reader = new EntityDataReader<T>(columns, items);

            foreach (DataRow row in table.Rows)
            {
                Assert.True(reader.Read());
                for (var i = 0; i < columns.Count; i++)
                {
                    Assert.Equal($"{columns[i].Name}: {Exactly(row[i])}", $"{columns[i].Name}: {Exactly(reader.GetValue(i))}");
                    Assert.Equal(row[i] is DBNull, reader.IsDBNull(i));
                    if (row[i] is not DBNull)
                        Assert.True(reader.GetFieldType(i).IsInstanceOfType(reader.GetValue(i)), columns[i].Name);
                }
            }

            Assert.False(reader.Read());
        }

        [Theory]
        [InlineData(DateTimeKind.Utc)]
        [InlineData(DateTimeKind.Local)]
        [InlineData(DateTimeKind.Unspecified)]
        public void Every_value_is_the_one_a_data_table_would_have_stored(DateTimeKind kind)
        {
            AssertSameAsADataTable(KindColumns(), Full(kind), new Kinds());
        }

        [Fact]
        public void The_values_of_handled_columns_are_the_ones_a_data_table_would_have_stored()
        {
            var full = new Contact
            {
                Id = new OrderId(3),
                Email = new Email("a@b.c"),
                Backup = new Email("d@e.f"),
                Total = new Money(45.5m),
                Discount = new Money(0.25m),
                Priority = Priority.High,
                Previous = Priority.Low,
                Parent = new OrderId(2),
            };

            AssertSameAsADataTable(ContactColumns(), full, new Contact { Email = null! });
        }

        [Fact]
        public void A_date_is_written_without_a_kind()
        {
            var columns = KindColumns();
            using var reader = new EntityDataReader<Kinds>(columns, [Full(DateTimeKind.Utc)]);
            reader.Read();

            Assert.Equal(DateTimeKind.Unspecified, reader.GetDateTime(reader.GetOrdinal("Moment")).Kind);
        }

        [Theory]
        [InlineData("Int", typeof(int))]
        [InlineData("Long", typeof(long))]
        [InlineData("Amount", typeof(decimal))]
        [InlineData("Token", typeof(Guid))]
        [InlineData("Blob", typeof(byte[]))]
        [InlineData("MaybeMoment", typeof(DateTime))]
        [InlineData("MaybeStamp", typeof(DateTimeOffset))]
        [InlineData("MaybeInt", typeof(int))]
        [InlineData("Colour", typeof(int))]
        [InlineData("MaybeColour", typeof(int))]
        [InlineData("Flags", typeof(byte))]
        [InlineData("Tags", typeof(string))]
        [InlineData("Anything", typeof(object))]
        [InlineData("Ordered", typeof(IComparable))]
        public void A_column_reports_the_type_its_values_are_of(string column, Type expected)
        {
            using var reader = new EntityDataReader<Kinds>(KindColumns(), []);

            var ordinal = reader.GetOrdinal(column);

            Assert.Equal(expected, reader.GetFieldType(ordinal));
            Assert.Equal(expected.Name, reader.GetDataTypeName(ordinal));
        }

        [Theory]
        [InlineData(5, typeof(long), 5L)]
        [InlineData((short)5, typeof(int), 5)]
        [InlineData(Colour.Red, typeof(int), 1)]
        [InlineData(5, typeof(IComparable), 5)]
        public void A_value_of_another_type_than_its_column_is_converted_to_it(object value, Type type, object expected)
        {
            var converted = StoredValues.As(value, type);

            Assert.Equal(expected, converted);
            Assert.Equal(expected.GetType(), converted.GetType());
        }

        [Fact]
        public void A_database_null_stays_one_whatever_the_type_of_its_column()
        {
            Assert.Equal(DBNull.Value, StoredValues.As(DBNull.Value, typeof(int)));
        }

        [Fact]
        public void The_columns_are_those_given_in_their_order()
        {
            var columns = ContactColumns();
            using var reader = new EntityDataReader<Contact>(columns, []);

            Assert.Equal(columns.Count, reader.FieldCount);
            Assert.Equal(columns.Select(c => c.Name), Enumerable.Range(0, reader.FieldCount).Select(reader.GetName));
            Assert.All(columns.Select((c, i) => (c.Name, i)), c => Assert.Equal(c.i, reader.GetOrdinal(c.Name)));
        }

        private sealed class Twins
        {
            public string Code { get; set; } = "upper";

            [Column(Name = "code")]
            public string Lower { get; set; } = "lower";
        }

        [Fact]
        public void A_name_is_found_exactly_first_and_without_regard_to_case_then()
        {
            var twins = TableDescriptorFactory.Create(typeof(Twins), TypeHandlerHarness.SqlServer().DatabaseFormatter).Columns;
            using var reader = new EntityDataReader<Twins>(twins, []);
            using var contacts = new EntityDataReader<Contact>(ContactColumns(), []);

            Assert.Equal(1, reader.GetOrdinal("code"));
            Assert.Equal(0, reader.GetOrdinal("Code"));
            Assert.Equal(contacts.GetOrdinal("Email"), contacts.GetOrdinal("EMAIL"));
        }

        [Theory]
        [InlineData("Missing")]
        [InlineData("CODE")]
        public void A_name_that_is_no_column_or_more_than_one_is_refused(string name)
        {
            var twins = TableDescriptorFactory.Create(typeof(Twins), TypeHandlerHarness.SqlServer().DatabaseFormatter).Columns;
            using var reader = new EntityDataReader<Twins>(twins, []);

            var refused = Assert.Throws<IndexOutOfRangeException>(() => reader.GetOrdinal(name));

            Assert.Contains(name, refused.Message, StringComparison.Ordinal);
        }

        private sealed class Row
        {
            public int Position { get; set; }
        }

        private sealed class Source(int count) : IEnumerable<Row>
        {
            public int Given { get; private set; }
            public int Passes { get; private set; }
            public int Disposals { get; private set; }

            public IEnumerator<Row> GetEnumerator()
            {
                ++Passes;
                return Rows();
            }

            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

            private IEnumerator<Row> Rows()
            {
                try
                {
                    for (var i = 0; i < count; ++i)
                    {
                        ++Given;
                        yield return new Row { Position = i };
                    }
                }
                finally
                {
                    ++Disposals;
                }
            }
        }

        private static IReadOnlyList<ColumnDescriptor> RowColumns()
            => TableDescriptorFactory.Create(typeof(Row), TypeHandlerHarness.SqlServer().DatabaseFormatter).Columns;

        [Fact]
        public void Nothing_is_read_from_the_source_before_a_row_is_asked_for()
        {
            var source = new Source(3);

            using var reader = new EntityDataReader<Row>(RowColumns(), source);

            Assert.Equal(1, reader.FieldCount);
            Assert.Equal(0, source.Passes);
        }

        [Fact]
        public async Task Each_row_takes_one_item_from_the_source()
        {
            var source = new Source(3);
            await using var reader = new EntityDataReader<Row>(RowColumns(), source);

            for (var i = 0; i < 3; ++i)
            {
                Assert.True(await reader.ReadAsync(TestContext.Current.CancellationToken));
                Assert.Equal(i + 1, source.Given);
                Assert.Equal(i, reader.GetInt32(0));
            }

            Assert.False(reader.Read());
            Assert.False(reader.Read());
            Assert.Equal(1, source.Passes);
        }

        [Fact]
        public void Asking_whether_there_are_rows_keeps_the_first_one_for_the_next_read()
        {
            var source = new Source(2);
            using var reader = new EntityDataReader<Row>(RowColumns(), source);

            Assert.True(reader.HasRows);
            Assert.True(reader.HasRows);
            Assert.Equal(1, source.Given);
            Assert.True(reader.Read());
            Assert.Equal(1, source.Given);
            Assert.Equal(0, reader.GetInt32(0));
            Assert.True(reader.Read());
            Assert.Equal(1, reader.GetInt32(0));
            Assert.False(reader.Read());
            Assert.True(reader.HasRows);
        }

        [Fact]
        public void An_empty_source_has_no_rows()
        {
            var source = new Source(0);
            using var reader = new EntityDataReader<Row>(RowColumns(), source);

            Assert.False(reader.HasRows);
            Assert.False(reader.Read());
            Assert.Equal(1, source.Passes);
        }

        [Fact]
        public void A_value_is_only_there_while_the_reader_is_on_a_row()
        {
            using var reader = new EntityDataReader<Row>(RowColumns(), [new Row()]);

            Assert.Throws<InvalidOperationException>(() => reader.GetValue(0));
            Assert.True(reader.Read());
            Assert.Equal(0, reader.GetValue(0));
            Assert.False(reader.Read());
            Assert.Throws<InvalidOperationException>(() => reader.GetValue(0));
        }

        [Fact]
        public void Closing_releases_the_source_and_refuses_further_reading()
        {
            var source = new Source(3);
            var reader = new EntityDataReader<Row>(RowColumns(), source);
            reader.Read();
            Assert.False(reader.IsClosed);

            reader.Dispose();
            reader.Close();

            Assert.True(reader.IsClosed);
            Assert.Equal(1, source.Disposals);
            Assert.Throws<InvalidOperationException>(() => reader.Read());
            Assert.Throws<InvalidOperationException>(() => reader.GetValue(0));
        }

        private sealed class Counted(int value)
        {
            public int Value { get; } = value;
        }

        private sealed class CountedRow
        {
            public Counted? Value { get; set; }
        }

        [Fact]
        public void The_values_of_a_row_are_made_once_however_often_they_are_asked_for()
        {
            var made = 0;
            var builder = TypeHandlerHarness.SqlServer(b => b.AddTypeHandler<Counted, int>(c => c.Value + made++, v => new Counted(v)));
            var columns = TableDescriptorFactory.Create(typeof(CountedRow), builder.DatabaseFormatter).Columns;
            using var reader = new EntityDataReader<CountedRow>(columns, [new CountedRow { Value = new Counted(10) }]);

            reader.Read();

            Assert.Equal(10, reader.GetValue(0));
            Assert.Equal(10, reader.GetValue(0));
            Assert.Equal(1, made);
        }

        [Fact]
        public void Every_way_of_reading_a_value_gives_the_value_of_the_column()
        {
            var columns = KindColumns();
            var item = Full(DateTimeKind.Unspecified);
            using var reader = new EntityDataReader<Kinds>(columns, [item]);
            reader.Read();
            int At(string name) => reader.GetOrdinal(name);

            Assert.Equal(item.Flag, reader.GetBoolean(At("Flag")));
            Assert.Equal(item.Byte, reader.GetByte(At("Byte")));
            Assert.Equal(item.Letter, reader.GetChar(At("Letter")));
            Assert.Equal(item.Moment, reader.GetDateTime(At("Moment")));
            Assert.Equal(item.Amount, reader.GetDecimal(At("Amount")));
            Assert.Equal(item.Ratio, reader.GetDouble(At("Ratio")));
            Assert.Equal(item.Single, reader.GetFloat(At("Single")));
            Assert.Equal(item.Token, reader.GetGuid(At("Token")));
            Assert.Equal(item.Short, reader.GetInt16(At("Short")));
            Assert.Equal(item.Int, reader.GetInt32(At("Int")));
            Assert.Equal(item.Long, reader.GetInt64(At("Long")));
            Assert.Equal(item.Text, reader.GetString(At("Text")));
            Assert.Equal(item.Text, reader["Text"]);
            Assert.Equal(item.Int, reader[At("Int")]);
            Assert.Equal(item.Day, reader.GetFieldValue<DateOnly>(At("Day")));
        }

        [Fact]
        public void The_values_are_copied_as_far_as_the_array_given_reaches()
        {
            var columns = RowColumns();
            using var reader = new EntityDataReader<Row>(columns, [new Row { Position = 4 }]);
            reader.Read();
            var exact = new object[1];
            var larger = new object[3];

            Assert.Equal(1, reader.GetValues(exact));
            Assert.Equal(1, reader.GetValues(larger));
            Assert.Equal(0, reader.GetValues([]));
            Assert.Equal([4], exact);
            Assert.Equal([4, null!, null!], larger);
        }

        [Fact]
        public void Bytes_and_characters_are_copied_from_the_offset_asked_for()
        {
            using var reader = new EntityDataReader<Kinds>(KindColumns(), [Full(DateTimeKind.Utc)]);
            reader.Read();
            var blob = reader.GetOrdinal("Blob");
            var text = reader.GetOrdinal("Text");
            var bytes = new byte[4];
            var characters = new char[2];

            Assert.Equal(3, reader.GetBytes(blob, 0, null, 0, 0));
            Assert.Equal(2, reader.GetBytes(blob, 1, bytes, 1, 3));
            Assert.Equal([0, 2, 3, 0], bytes);
            Assert.Equal(0, reader.GetBytes(blob, 10, bytes, 0, 1));
            Assert.Equal(4, reader.GetChars(text, 0, null, 0, 0));
            Assert.Equal(2, reader.GetChars(text, 1, characters, 0, 2));
            Assert.Equal("ex", new string(characters));
        }

        [Fact]
        public void It_is_one_result_set_that_changes_no_row()
        {
            using var reader = new EntityDataReader<Row>(RowColumns(), [new Row()]);

            Assert.Equal(0, reader.Depth);
            Assert.Equal(-1, reader.RecordsAffected);
            Assert.False(reader.NextResult());
        }

        [Fact]
        public void It_can_be_enumerated_as_records()
        {
            using var reader = new EntityDataReader<Row>(RowColumns(), [new Row { Position = 1 }, new Row { Position = 2 }]);

            var positions = new List<int>();
            foreach (IDataRecord record in reader)
                positions.Add(record.GetInt32(0));

            Assert.Equal([1, 2], positions);
        }

        [Fact]
        public void A_data_table_can_be_loaded_from_it()
        {
            var columns = ContactColumns();
            using var reader = new EntityDataReader<Contact>(columns, [new Contact { Id = new OrderId(3), Email = new Email("a@b.c") }]);
            var table = new DataTable("Contacts");

            table.Load(reader);

            Assert.Equal("Contacts", table.TableName);
            Assert.Equal(columns.Select(c => c.Name), table.Columns.Cast<DataColumn>().Select(c => c.ColumnName));
            Assert.Equal(3, table.Rows[0]["Id"]);
            Assert.Equal("a@b.c", table.Rows[0]["Email"]);
            Assert.Equal(DBNull.Value, table.Rows[0]["Backup"]);
        }

        //A provider that reads again after a failure must not take the rows before it for all of them.
        [Fact]
        public async Task A_source_that_failed_goes_on_failing_however_it_is_asked()
        {
            static IEnumerable<Row> Failing()
            {
                yield return new Row();
                throw new InvalidDataException("lost");
            }

            await using var reader = new EntityDataReader<Row>(RowColumns(), Failing());
            Assert.True(reader.Read());
            var first = Assert.Throws<InvalidDataException>(() => reader.Read());

            Assert.Same(first, Assert.Throws<InvalidDataException>(() => reader.Read()));
            Assert.Same(first, Assert.Throws<InvalidDataException>(() => reader.HasRows));
            Assert.Same(first, await Assert.ThrowsAsync<InvalidDataException>(() => reader.ReadAsync(TestContext.Current.CancellationToken)));
        }

        [Fact]
        public void A_source_that_fails_on_its_first_item_has_not_said_it_is_empty()
        {
            static IEnumerable<Row> Failing()
            {
                yield return Fail();

                static Row Fail() => throw new InvalidDataException("lost");
            }

            using var reader = new EntityDataReader<Row>(RowColumns(), Failing());
            var first = Assert.Throws<InvalidDataException>(() => reader.HasRows);

            Assert.Same(first, Assert.Throws<InvalidDataException>(() => reader.HasRows));
            Assert.Same(first, Assert.Throws<InvalidDataException>(() => reader.Read()));
        }

        private sealed class Refused;

        private sealed class RefusedRow
        {
            public Refused? Value { get; set; }
        }

        [Fact]
        public void A_row_that_could_not_be_converted_is_not_passed_over()
        {
            var builder = TypeHandlerHarness.SqlServer(b => b.AddTypeHandler<Refused, int>(_ => throw new InvalidDataException("refused"), _ => new Refused()));
            var columns = TableDescriptorFactory.Create(typeof(RefusedRow), builder.DatabaseFormatter).Columns;
            using var reader = new EntityDataReader<RefusedRow>(columns, [new RefusedRow { Value = new Refused() }, new RefusedRow()]);
            var first = Assert.Throws<InvalidDataException>(() => reader.Read());

            Assert.Same(first, Assert.Throws<InvalidDataException>(() => reader.Read()));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void A_closed_reader_has_no_rows_and_takes_nothing_from_the_source(bool readFirst)
        {
            var source = new Source(3);
            var reader = new EntityDataReader<Row>(RowColumns(), source);
            if (readFirst)
                reader.Read();

            reader.Close();

            Assert.False(reader.HasRows);
            Assert.Equal(readFirst ? 1 : 0, source.Passes);
        }

        [Fact]
        public void A_failure_of_the_source_reaches_the_reader_as_it_is()
        {
            static IEnumerable<Row> Failing()
            {
                yield return new Row();
                throw new InvalidDataException("lost");
            }

            using var reader = new EntityDataReader<Row>(RowColumns(), Failing());

            Assert.True(reader.Read());
            Assert.Equal("lost", Assert.Throws<InvalidDataException>(() => reader.Read()).Message);
            Assert.Throws<InvalidOperationException>(() => reader.GetValue(0));
        }
    }
}
