using System.Buffers;
using System.Collections;
using System.Data.Common;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Descriptors;
using cl2j.Database.Helpers;
using cl2j.Database.SqlServer;
using Xunit;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     The list of a query is made once, at its final size: the rows are gathered in arrays of the
    ///     shared pool, so nothing large is allocated to be thrown away (issue #254).
    /// </summary>
    public class QueryListTests
    {
        private static TableDescriptor Describe<T>() => TableDescriptorFactory.Create(typeof(T), new SqlServerCommandBuilder().DatabaseFormatter);

        [Theory]
        [InlineData(1)]
        [InlineData(5)]
        [InlineData(16)]
        [InlineData(17)]
        [InlineData(1000)]
        public async Task The_list_holds_the_rows_in_order_and_no_room_to_spare(int rows)
        {
            var list = await new NumberReader(rows).Read<Number>(Describe<Number>());

            Assert.Equal(Enumerable.Range(0, rows), list.Select(n => n.Value));
            Assert.Equal(rows, list.Capacity);
        }

        [Fact]
        public async Task A_large_result_allocates_its_rows_and_one_array()
        {
            const int Rows = 10_000;
            var descriptor = Describe<Measured>();
            //The first read builds the row reader and leaves its arrays in the pool.
            await new NumberReader(Rows).Read<Measured>(descriptor);
            var reader = new NumberReader(Rows);

            var before = GC.GetAllocatedBytesForCurrentThread();
            var list = await reader.Read<Measured>(descriptor);
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.Equal(Rows, list.Count);
            //24 bytes for a row, 8 for its place in the list.
            Assert.InRange(allocated, Rows * 32, (Rows * 32) + 4096);
        }

        [Theory]
        [InlineData(3)]
        [InlineData(40)]
        public async Task The_arrays_are_cleared_and_returned(int rows)
        {
            var primed = Prime<Returned>();

            await new NumberReader(rows).Read<Returned>(Describe<Returned>());

            AssertBackInThePool(primed);
        }

        [Fact]
        public async Task A_row_that_fails_to_read_leaves_the_arrays_cleared_and_returned()
        {
            var primed = Prime<Failing>();
            var reader = new NumberReader(10, failsAt: 4);

            await Assert.ThrowsAsync<InvalidOperationException>(() => reader.Read<Failing>(Describe<Failing>()));

            Assert.True(reader.IsClosed);
            AssertBackInThePool(primed);
        }

        //The pool keeps, for each thread, the last array returned of a size: the next rent is that one.
        //Read completes on the calling thread, so what it rented and returned is what comes back.
        private static T[] Prime<T>()
        {
            var array = ArrayPool<T>.Shared.Rent(16);
            ArrayPool<T>.Shared.Return(array);
            return array;
        }

        private static void AssertBackInThePool<T>(T[] primed)
        {
            var rented = ArrayPool<T>.Shared.Rent(16);
            Assert.Same(primed, rented);
            Assert.All(rented, row => Assert.Null(row));
            ArrayPool<T>.Shared.Return(rented);
        }

        //A type for each test that looks at its pool, which is one per type.
        private class Number
        {
            public int Value { get; set; }
        }

        private sealed class Measured : Number;

        private sealed class Returned : Number;

        private sealed class Failing : Number;

        /// <summary>Rows of one integer, which it gives without boxing it.</summary>
        private sealed class NumberReader(int rows, int failsAt = -1) : DbDataReader
        {
            private int row = -1;
            private bool closed;

            //Boxed beforehand, so that a read allocates the row and nothing else.
            private readonly object[] values = [.. Enumerable.Range(0, rows).Select(i => (object)i)];

            public override int FieldCount => 1;
            public override bool HasRows => rows > 0;
            public override bool IsClosed => closed;
            public override string GetName(int ordinal) => nameof(Number.Value);
            public override int GetOrdinal(string name) => 0;
            public override bool Read() => ++row < rows;
            public override void Close() => closed = true;
            public override Type GetFieldType(int ordinal) => typeof(int);
            public override bool IsDBNull(int ordinal) => false;
            public override int GetInt32(int ordinal) => throw new NotSupportedException();

            public override object this[int ordinal] => throw new NotSupportedException();
            public override object this[string name] => throw new NotSupportedException();
            public override int Depth => 0;
            public override int RecordsAffected => 0;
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
            public override float GetFloat(int ordinal) => throw new NotSupportedException();
            public override Guid GetGuid(int ordinal) => throw new NotSupportedException();
            public override short GetInt16(int ordinal) => throw new NotSupportedException();
            public override long GetInt64(int ordinal) => throw new NotSupportedException();
            public override string GetString(int ordinal) => throw new NotSupportedException();
            public override object GetValue(int ordinal) => row != failsAt ? values[row] : throw new InvalidOperationException("The row cannot be read.");
            public override int GetValues(object[] values) => throw new NotSupportedException();
            public override IEnumerator GetEnumerator() => throw new NotSupportedException();
        }
    }
}
