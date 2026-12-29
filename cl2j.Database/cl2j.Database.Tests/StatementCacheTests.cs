using System.Collections;
using System.Data;
using System.Data.Common;
using System.Runtime.CompilerServices;
using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Descriptors;
using cl2j.Database.Helpers;
using Microsoft.Extensions.Logging;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     What the operations build once and keep (issue #252): the statements of the default table
    ///     of a type, per command builder; the key an insert reads back; no trace text when tracing is
    ///     off; ordinals taken by position when the result has the columns in the order of the type.
    /// </summary>
    public class StatementCacheTests
    {
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        private static Parcel NewParcel() => new() { Id = 3, Label = "a" };

        [Fact]
        public async Task The_statements_of_the_default_table_are_built_once_across_views()
        {
            var builder = new CountingBuilder();
            var database = new RecordingDatabase(builder);

            for (var i = 0; i < 2; i++)
            {
                await database.Table<Parcel>().Insert(NewParcel(), Token);
                await database.Table<Parcel>().QueryKey(3, Token);
            }

            Assert.Equal(1, builder.Inserts);
            Assert.Equal(1, builder.SelectsByKey);
        }

        [Fact]
        public async Task The_statements_of_the_default_table_are_built_once_across_databases_of_one_builder()
        {
            var builder = new CountingBuilder();

            await new RecordingDatabase(builder).Table<Parcel>().Insert(NewParcel(), Token);
            await new RecordingDatabase(builder).Table<Parcel>().Insert(NewParcel(), Token);

            Assert.Equal(1, builder.Inserts);
        }

        [Fact]
        public async Task A_derived_builder_is_asked_for_its_own_text()
        {
            var plain = new RecordingDatabase(new CountingBuilder());
            var derived = new RecordingDatabase(new InsertByTable());

            await plain.Table<Parcel>().Insert(NewParcel(), Token);
            await derived.Table<Parcel>().Insert(NewParcel(), Token);

            var written = plain.Connections.Single().Commands.Single().CommandText;
            Assert.Equal(written + " /*both*/", derived.Connections.Single().Commands.Single().CommandText);
        }

        [Fact]
        public async Task A_table_named_at_run_time_keeps_its_statements_in_its_view()
        {
            var builder = new CountingBuilder();
            var database = new RecordingDatabase(builder);
            var view = database.Table<Parcel>("Parcels_2", "sales");

            await view.Insert(NewParcel(), Token);
            await view.Insert(NewParcel(), Token);
            await database.Table<Parcel>("Parcels_2", "sales").Insert(NewParcel(), Token);

            Assert.Equal(2, builder.Inserts);
        }

        [Fact]
        public async Task The_key_an_insert_reads_back_is_looked_up_once()
        {
            var builder = new CountingBuilder();
            var database = new RecordingDatabase(builder)
            {
                Configure = connection => connection.ScalarResult = 8,
            };

            await database.Table<Parcel>().Insert(NewParcel(), Token);
            var asked = builder.ReadBacksAsked;

            var parcel = NewParcel();
            await database.Table<Parcel>().Insert(parcel, Token);

            Assert.Equal(asked, builder.ReadBacksAsked);
            Assert.Equal(8, parcel.Id);
        }

        [Fact]
        public async Task The_parameters_of_a_query_are_not_formatted_when_tracing_is_off()
        {
            var logger = new LevelLogger(LogLevel.Information);
            var database = new RecordingDatabase(new CountingBuilder(), logger: logger);
            var param = new Formatted();
            await using var session = await database.OpenSession(Token);

            await session.Query<Parcel>("SELECT 1", param, Token);

            Assert.Equal(0, param.Times);
            Assert.Empty(logger.Lines);
        }

        [Fact]
        public async Task The_result_of_an_insert_is_not_formatted_when_tracing_is_off()
        {
            var logger = new LevelLogger(LogLevel.Information);
            var result = new Formatted();
            var database = new RecordingDatabase(new CountingBuilder(), logger: logger)
            {
                Configure = connection => connection.ScalarResult = result,
            };

            await database.Table<Unkeyed>().Insert(new Unkeyed(), Token);

            Assert.Equal(0, result.Times);
            Assert.Empty(logger.Lines);
        }

        [Fact]
        public async Task The_trace_lines_are_the_same_when_tracing_is_on()
        {
            var logger = new LevelLogger(LogLevel.Trace);
            var database = new RecordingDatabase(new CountingBuilder(), logger: logger)
            {
                Configure = connection => connection.ScalarResult = new Formatted(),
            };

            await database.Table<Unkeyed>().Insert(new Unkeyed(), Token);
            var statement = database.Connections.Single().Commands.Single().CommandText;

            Assert.Equal($"{statement} --> 'formatted'", Assert.Single(logger.Lines));
        }

        [Fact]
        public void Columns_in_the_order_of_the_type_are_read_by_position()
        {
            var reader = new CountingReader("Id", "Label");

            var ordinals = RowReader().GetOrdinals(reader);

            Assert.Equal([0, 1], ordinals);
            Assert.Empty(reader.Asked);
        }

        [Fact]
        public void Columns_are_looked_up_by_name_from_the_first_difference()
        {
            var reader = new CountingReader("Id", "Other", "Label");

            var ordinals = RowReader().GetOrdinals(reader);

            Assert.Equal([0, 2], ordinals);
            Assert.Equal(["Label"], reader.Asked);
        }

        [Fact]
        public void Columns_whose_names_differ_only_by_case_are_all_looked_up_by_name()
        {
            var descriptor = TableDescriptorFactory.Create(typeof(Cased), new CountingBuilder());
            var reader = new CountingReader("Name", "name");

            DbReaderExtensions.GetRowReader<Cased>(descriptor).GetOrdinals(reader);

            Assert.Equal(["Name", "name"], reader.Asked);
        }

        [Fact]
        public void A_missing_column_fails_as_a_lookup_by_name_does()
        {
            var reader = new CountingReader("Id");

            Assert.Throws<ArgumentException>(() => RowReader().GetOrdinals(reader));

            Assert.Equal(["Label"], reader.Asked);
        }

        private static DbRowReader<Parcel> RowReader()
            => DbReaderExtensions.GetRowReader<Parcel>(TableDescriptorFactory.Create(typeof(Parcel), new CountingBuilder()));

        internal sealed class Unkeyed
        {
            public int Value { get; set; }
        }

        internal sealed class Cased
        {
            public int Name { get; set; }

#pragma warning disable IDE1006 // two names that differ only by case are what is tested
            public int name { get; set; }
#pragma warning restore IDE1006
        }

        private sealed class Formatted
        {
            private int times;

            public int Times => times;

            public override string ToString()
            {
                times++;
                return "formatted";
            }
        }

        private sealed class CountingBuilder : TestProviderCommandBuilder
        {
            public int Inserts { get; private set; }

            public int SelectsByKey { get; private set; }

            public int ReadBacksAsked { get; private set; }

            public override TextStatement GetInsertStatement(TableDescriptor table)
            {
                Inserts++;
                return base.GetInsertStatement(table);
            }

            public override TextStatement GetQueryByKeyStatement(TableDescriptor table)
            {
                SelectsByKey++;
                return base.GetQueryByKeyStatement(table);
            }

            public override bool HasIdentityReadBack(ColumnDescriptor column)
            {
                ReadBacksAsked++;
                return base.HasIdentityReadBack(column);
            }
        }

        private sealed class LevelLogger(LogLevel minimum) : ILogger
        {
            public List<string> Lines { get; } = [];

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel >= minimum;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (IsEnabled(logLevel))
                    Lines.Add(formatter(state, exception));
            }
        }

        //A result set with no rows, which records the names asked for.
        private sealed class CountingReader(params string[] names) : DbDataReader
        {
            public List<string> Asked { get; } = [];

            public override int FieldCount => names.Length;

            public override string GetName(int ordinal) => names[ordinal];

            public override int GetOrdinal(string name)
            {
                Asked.Add(name);
                var ordinal = Array.IndexOf(names, name);
                return ordinal >= 0 ? ordinal : throw new ArgumentException($"No column '{name}'.");
            }

            public override object this[int ordinal] => throw new NotSupportedException();
            public override object this[string name] => throw new NotSupportedException();
            public override int Depth => 0;
            public override bool HasRows => false;
            public override bool IsClosed => false;
            public override int RecordsAffected => 0;
            public override bool Read() => false;
            public override bool NextResult() => false;
            public override bool GetBoolean(int ordinal) => throw new NotSupportedException();
            public override byte GetByte(int ordinal) => throw new NotSupportedException();
            public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => throw new NotSupportedException();
            public override char GetChar(int ordinal) => throw new NotSupportedException();
            public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) => throw new NotSupportedException();
            public override string GetDataTypeName(int ordinal) => throw new NotSupportedException();
            public override DateTime GetDateTime(int ordinal) => throw new NotSupportedException();
            public override decimal GetDecimal(int ordinal) => throw new NotSupportedException();
            public override double GetDouble(int ordinal) => throw new NotSupportedException();
            public override Type GetFieldType(int ordinal) => throw new NotSupportedException();
            public override float GetFloat(int ordinal) => throw new NotSupportedException();
            public override Guid GetGuid(int ordinal) => throw new NotSupportedException();
            public override short GetInt16(int ordinal) => throw new NotSupportedException();
            public override int GetInt32(int ordinal) => throw new NotSupportedException();
            public override long GetInt64(int ordinal) => throw new NotSupportedException();
            public override string GetString(int ordinal) => throw new NotSupportedException();
            public override object GetValue(int ordinal) => throw new NotSupportedException();
            public override int GetValues(object[] values) => throw new NotSupportedException();
            public override bool IsDBNull(int ordinal) => throw new NotSupportedException();
            public override IEnumerator GetEnumerator() => throw new NotSupportedException();
        }
    }
}
