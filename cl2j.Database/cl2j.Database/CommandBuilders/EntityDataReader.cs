using System.Collections;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Runtime.ExceptionServices;
using cl2j.Database.Descriptors;
using cl2j.Database.Helpers;

namespace cl2j.Database.CommandBuilders
{
    /// <summary>
    ///     The rows of a bulk insert, read from the items one at a time as the provider asks for them:
    ///     one column per column to write, in their order, named as they are. The values of a row are
    ///     made once, when it is read, and are of the type <see cref="GetFieldType"/> reports, or
    ///     <see cref="DBNull"/>.
    /// </summary>
    internal sealed class EntityDataReader<T>(IReadOnlyList<ColumnDescriptor> columns, IEnumerable<T> items) : DbDataReader
    {
        private readonly Type[] types = [.. columns.Select(StoredValues.TypeOf)];
        private readonly object[] values = new object[columns.Count];

        private IEnumerator<T>? enumerator;

        //The enumerator was moved to its first item by HasRows, and Read has not handed it over yet.
        private bool ahead;
        private bool ended;
        private bool onRow;
        private bool closed;
        private bool? hasRows;

        //A reader that failed goes on failing: read again, it would take the rows before the failure
        //for all of them, or pass over the row that could not be converted.
        private ExceptionDispatchInfo? failure;

        public override int FieldCount => columns.Count;

        public override int Depth => 0;

        public override int RecordsAffected => -1;

        public override bool IsClosed => closed;

        //Takes the first item ahead of Read, the only one it can tell without reading the source.
        public override bool HasRows
        {
            get
            {
                if (closed)
                    return false;

                failure?.Throw();
                if (hasRows is null)
                {
                    try
                    {
                        ahead = MoveNext();
                    }
                    catch (Exception exception)
                    {
                        failure = ExceptionDispatchInfo.Capture(exception);
                        throw;
                    }
                }

                return hasRows == true;
            }
        }

        public override object this[int ordinal] => GetValue(ordinal);

        public override object this[string name] => GetValue(GetOrdinal(name));

        public override bool Read()
        {
            if (closed)
                throw new InvalidOperationException("The reader is closed.");

            onRow = false;
            failure?.Throw();
            try
            {
                var found = ahead || MoveNext();
                ahead = false;
                if (!found)
                    return false;

                var item = enumerator!.Current;
                for (var i = 0; i < values.Length; ++i)
                    values[i] = StoredValues.As(StoredValues.Of(item, columns[i]), types[i]);
            }
            catch (Exception exception)
            {
                failure = ExceptionDispatchInfo.Capture(exception);
                throw;
            }

            onRow = true;
            return true;
        }

        //The end is remembered: a source is not asked for an item after it said it has no more.
        private bool MoveNext()
        {
            if (ended)
                return false;

            enumerator ??= items.GetEnumerator();
            var moved = enumerator.MoveNext();
            hasRows ??= moved;
            ended = !moved;
            return moved;
        }

        public override bool NextResult() => false;

        public override void Close()
        {
            closed = true;
            onRow = false;
            enumerator?.Dispose();
            enumerator = null;
        }

        public override string GetName(int ordinal) => columns[ordinal].Name;

        //As a DataTable finds a column: by its exact name, else by the one name that differs by case.
        public override int GetOrdinal(string name)
        {
            var found = -1;
            var matches = 0;
            for (var i = 0; i < columns.Count; ++i)
            {
                if (string.Equals(columns[i].Name, name, StringComparison.Ordinal))
                    return i;

                if (string.Equals(columns[i].Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    found = i;
                    ++matches;
                }
            }

            if (matches == 1)
                return found;

#pragma warning disable CA2201 // DbDataReader.GetOrdinal documents this exception for a name it has no column of.
            throw new IndexOutOfRangeException($"No column, or more than one, is named '{name}'.");
#pragma warning restore CA2201
        }

        public override Type GetFieldType(int ordinal) => types[ordinal];

        public override string GetDataTypeName(int ordinal) => types[ordinal].Name;

        public override object GetValue(int ordinal)
            => onRow ? values[ordinal] : throw new InvalidOperationException("The reader is not on a row.");

        public override int GetValues(object[] values)
        {
            var count = Math.Min(values.Length, FieldCount);
            for (var i = 0; i < count; ++i)
                values[i] = GetValue(i);

            return count;
        }

        public override bool IsDBNull(int ordinal) => GetValue(ordinal) is DBNull;

        public override bool GetBoolean(int ordinal) => (bool)GetValue(ordinal);

        public override byte GetByte(int ordinal) => (byte)GetValue(ordinal);

        public override char GetChar(int ordinal) => (char)GetValue(ordinal);

        public override DateTime GetDateTime(int ordinal) => (DateTime)GetValue(ordinal);

        public override decimal GetDecimal(int ordinal) => (decimal)GetValue(ordinal);

        public override double GetDouble(int ordinal) => (double)GetValue(ordinal);

        public override float GetFloat(int ordinal) => (float)GetValue(ordinal);

        public override Guid GetGuid(int ordinal) => (Guid)GetValue(ordinal);

        public override short GetInt16(int ordinal) => (short)GetValue(ordinal);

        public override int GetInt32(int ordinal) => (int)GetValue(ordinal);

        public override long GetInt64(int ordinal) => (long)GetValue(ordinal);

        public override string GetString(int ordinal) => (string)GetValue(ordinal);

        public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length)
            => Copy((byte[])GetValue(ordinal), dataOffset, buffer, bufferOffset, length);

        public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length)
            => Copy(GetString(ordinal).ToCharArray(), dataOffset, buffer, bufferOffset, length);

        //Without a buffer, the length of the data, as ADO.NET asks of GetBytes and GetChars.
        private static long Copy<TElement>(TElement[] data, long dataOffset, TElement[]? buffer, int bufferOffset, int length)
        {
            if (buffer is null)
                return data.Length;

            var start = (int)Math.Min(dataOffset, data.Length);
            var count = Math.Min(length, data.Length - start);
            Array.Copy(data, start, buffer, bufferOffset, count);
            return count;
        }

        public override IEnumerator GetEnumerator() => new DbEnumerator(this);

        //What DataTable.Load asks for before the rows.
        public override DataTable GetSchemaTable()
        {
            var schema = new DataTable("SchemaTable") { Locale = CultureInfo.InvariantCulture };
            schema.Columns.Add(SchemaTableColumn.ColumnName, typeof(string));
            schema.Columns.Add(SchemaTableColumn.ColumnOrdinal, typeof(int));
            schema.Columns.Add(SchemaTableColumn.DataType, typeof(Type));
            schema.Columns.Add(SchemaTableColumn.AllowDBNull, typeof(bool));
            schema.Columns.Add(SchemaTableColumn.ColumnSize, typeof(int));

            //-1: the values have no fixed size.
            for (var i = 0; i < columns.Count; ++i)
                schema.Rows.Add(columns[i].Name, i, types[i], true, -1);

            return schema;
        }
    }
}
