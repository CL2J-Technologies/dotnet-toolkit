using System.Collections;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     A connection, open until it is closed, that talks to nothing. Commands made from it accept parameters, report
    ///     one affected row, return no scalar and read an empty result set with the columns the test
    ///     gives it. It exists so the public paths of <c>ConnectionExtensions</c> can be run end to
    ///     end, as far as the point where a server would be needed.
    /// </summary>
    internal sealed class RecordingDbConnection : DbConnection
    {
        /// <summary>The columns of the empty result set a reader command returns.</summary>
        public DataTable ReaderShape { get; set; } = new();

        /// <summary>The number of rows a non-query command reports it affected.</summary>
        public int RowsAffected { get; set; } = 1;

        /// <summary>What a scalar command returns.</summary>
        public object? ScalarResult { get; set; }

        /// <summary>
        ///     Makes the parameters of the commands, for a test that needs a provider's own inference
        ///     of type and precision. Without one they are <see cref="RecordingDbParameter"/>.
        /// </summary>
        public Func<DbParameter>? ParameterFactory { get; set; }

        /// <summary>The commands created from this connection, in order.</summary>
        public List<RecordingDbCommand> Commands { get; } = [];

        [AllowNull]
        public override string ConnectionString { get; set; } = string.Empty;

        public override string Database => string.Empty;
        public override string DataSource => string.Empty;
        public override string ServerVersion => string.Empty;
        private ConnectionState state = ConnectionState.Open;

        public override ConnectionState State => state;

        public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();
        /// <summary>True once the connection has been disposed.</summary>
        public bool WasDisposed { get; private set; }

        public override void Close() => state = ConnectionState.Closed;
        public override void Open() => state = ConnectionState.Open;

        //A driver refuses a command on a closed connection.
        internal void RequireOpen()
        {
            if (state != ConnectionState.Open)
                throw new InvalidOperationException("The connection is closed.");
        }

        protected override void Dispose(bool disposing)
        {
            WasDisposed = true;
            base.Dispose(disposing);
        }

        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();

        protected override DbCommand CreateDbCommand()
        {
            var command = new RecordingDbCommand(this);
            Commands.Add(command);
            return command;
        }
    }

    internal sealed class RecordingDbCommand(RecordingDbConnection connection) : DbCommand
    {
        private readonly RecordingParameterCollection parameters = new();

        [AllowNull]
        public override string CommandText { get; set; } = string.Empty;

        public override int CommandTimeout { get; set; }
        public override CommandType CommandType { get; set; }
        public override bool DesignTimeVisible { get; set; }
        public override UpdateRowSource UpdatedRowSource { get; set; }

        protected override DbConnection? DbConnection { get; set; } = connection;
        protected override DbParameterCollection DbParameterCollection => parameters;
        protected override DbTransaction? DbTransaction { get; set; }

        /// <summary>How many times <see cref="Cancel"/> was called.</summary>
        public int CancelCount { get; private set; }

        /// <summary>Thrown by <see cref="Cancel"/> when set, as a provider that cannot cancel would.</summary>
        public Exception? CancelFailure { get; set; }

        public override void Cancel()
        {
            ++CancelCount;
            if (CancelFailure is not null)
                throw CancelFailure;
        }

        public override int ExecuteNonQuery()
        {
            connection.RequireOpen();
            return connection.RowsAffected;
        }

        public override object? ExecuteScalar()
        {
            connection.RequireOpen();
            return connection.ScalarResult;
        }
        public override void Prepare() { }

        protected override DbParameter CreateDbParameter() => connection.ParameterFactory?.Invoke() ?? new RecordingDbParameter();

        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
        {
            connection.RequireOpen();
            return new DataTableReader(connection.ReaderShape);
        }
    }

    internal sealed class RecordingDbParameter : DbParameter
    {
        public override DbType DbType { get; set; } = DbType.String;
        public override ParameterDirection Direction { get; set; } = ParameterDirection.Input;
        public override bool IsNullable { get; set; }

        [AllowNull]
        public override string ParameterName { get; set; } = string.Empty;

        public override int Size { get; set; }

        [AllowNull]
        public override string SourceColumn { get; set; } = string.Empty;

        public override bool SourceColumnNullMapping { get; set; }
        public override object? Value { get; set; }

        public override void ResetDbType() { }
    }

    internal sealed class RecordingParameterCollection : DbParameterCollection
    {
        private readonly List<DbParameter> items = [];

        public override int Count => items.Count;
        public override object SyncRoot => ((ICollection)items).SyncRoot;

        public override int Add(object value)
        {
            items.Add((DbParameter)value);
            return items.Count - 1;
        }

        public override void AddRange(Array values)
        {
            foreach (var value in values)
                Add(value);
        }

        public override void Clear() => items.Clear();
        public override bool Contains(object value) => items.Contains((DbParameter)value);
        public override bool Contains(string value) => IndexOf(value) >= 0;
        public override void CopyTo(Array array, int index) => ((ICollection)items).CopyTo(array, index);
        public override IEnumerator GetEnumerator() => items.GetEnumerator();
        public override int IndexOf(object value) => items.IndexOf((DbParameter)value);
        public override int IndexOf(string parameterName) => items.FindIndex(p => p.ParameterName == parameterName);
        public override void Insert(int index, object value) => items.Insert(index, (DbParameter)value);
        public override void Remove(object value) => items.Remove((DbParameter)value);
        public override void RemoveAt(int index) => items.RemoveAt(index);
        public override void RemoveAt(string parameterName) => items.RemoveAt(IndexOf(parameterName));

        protected override DbParameter GetParameter(int index) => items[index];
        protected override DbParameter GetParameter(string parameterName) => items[IndexOf(parameterName)];
        protected override void SetParameter(int index, DbParameter value) => items[index] = value;
        protected override void SetParameter(string parameterName, DbParameter value) => items[IndexOf(parameterName)] = value;
    }
}
