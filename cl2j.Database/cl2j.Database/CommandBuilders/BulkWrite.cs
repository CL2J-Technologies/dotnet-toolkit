using System.Data.Common;
using cl2j.Database.Descriptors;

namespace cl2j.Database.CommandBuilders
{
    /// <summary>
    ///     What <see cref="RelationalCommandBuilder.WriteBulkAsync"/> is asked to write. The library
    ///     makes one for each bulk insert.
    /// </summary>
    public sealed class BulkWrite
    {
        internal BulkWrite(DbConnection connection, DbTransaction? transaction, TableDescriptor table, IReadOnlyList<ColumnDescriptor> columns, DbDataReader rows, int timeoutSeconds, bool openedForThisCall)
        {
            Connection = connection;
            Transaction = transaction;
            Table = table;
            Columns = columns;
            Rows = rows;
            TimeoutSeconds = timeoutSeconds;
            OpenedForThisCall = openedForThisCall;
        }

        /// <summary>An open connection that <see cref="RelationalCommandBuilder.Support"/> accepted.</summary>
        public DbConnection Connection { get; }

        /// <summary>The caller's transaction, or <c>null</c>.</summary>
        public DbTransaction? Transaction { get; }

        /// <summary>The destination table.</summary>
        public TableDescriptor Table { get; }

        /// <summary>The columns to write: keys the server supplies are not among them.</summary>
        public IReadOnlyList<ColumnDescriptor> Columns { get; }

        /// <summary>
        ///     The rows, forward only, read from the caller's items as they are asked for: one reader
        ///     column per entry of <see cref="Columns"/>, in the same order, named by
        ///     <see cref="ColumnDescriptor.Name"/>. The values are the stored ones (JSON serialized,
        ///     type handlers applied, an enum as its integer): each is of the type
        ///     <see cref="DbDataReader.GetFieldType"/> reports for its column, or
        ///     <see cref="DBNull"/>. <see cref="DbDataReader.HasRows"/> says whether there is anything
        ///     to write: it reads the first item, so that it generates that item's key and can throw
        ///     the failure of the source, as <see cref="DbDataReader.Read"/> does. A reader that
        ///     threw goes on throwing. It is valid only until <see cref="RelationalCommandBuilder.WriteBulkAsync"/>
        ///     returns. A library operation on <see cref="Connection"/> is refused until then.
        /// </summary>
        public DbDataReader Rows { get; }

        /// <summary>
        ///     The bulk insert timeout of the database or session that runs the operation, in whole
        ///     seconds (see <see cref="Databases.DatabaseOptions.GetBulkInsertTimeoutSeconds"/>). Zero
        ///     means no limit.
        /// </summary>
        public int TimeoutSeconds { get; }

        //Internal, read by the SQL Server provider: see OperationContext.OpenedForThisCall.
        internal bool OpenedForThisCall { get; }
    }
}
