using System.Data;
using System.Data.Common;
using System.Reflection;
using System.Runtime.ExceptionServices;
using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace cl2j.Database.Tests
{
    [Table("Parcels", Schema = "sales")]
    internal class Parcel
    {
        [Column(Key = KeyType.Key)]
        public int Id { get; set; }

        [Column(Length = 50)]
        public string Label { get; set; } = string.Empty;
    }

    internal sealed class DerivedParcel : Parcel
    {
    }

    internal sealed class Crate
    {
        [Column(Key = KeyType.Key)]
        public int Id { get; set; }
    }

    [Table("ParcelNotes")]
    internal sealed class ParcelNote
    {
        [Column(Key = KeyType.Key)]
        public int Id { get; set; }

        [ForeignKey("FK_ParcelNotes_Parcels", "Parcels", "Id", "sales")]
        public int Parcel { get; set; }
    }

    //A constraint name at the longest SQL Server takes, in characters that take two bytes each.
    [Table("LongNotes")]
    internal sealed class LongNote
    {
        public const string Constraint = "FK_ééééééééééééééééééééééééééééééééééééééééééééééééééééééééééééé";

        [Column(Key = KeyType.Key)]
        public int Id { get; set; }

        [ForeignKey(Constraint, "Parcels", "Id", "sales")]
        public int Parcel { get; set; }
    }

    /// <summary>
    ///     A database whose connections talk to nothing. It remembers every connection it hands out.
    /// </summary>
    internal sealed class RecordingDatabase(ICommandBuilder commandBuilder, DatabaseOptions? options = null, ILogger? logger = null)
        : BaseDatabase(commandBuilder, options ?? new DatabaseOptions(), logger ?? NullLogger.Instance)
    {
        public List<RecordingDbConnection> Connections { get; } = [];

        /// <summary>Prepares each new connection: its result set, its scalar.</summary>
        public Action<RecordingDbConnection>? Configure { get; set; }

        protected override Task<DbConnection> CreateConnection() => Task.FromResult<DbConnection>(Open());

        public RecordingDbConnection Open()
        {
            var connection = new RecordingDbConnection();
            Configure?.Invoke(connection);
            Connections.Add(connection);
            return connection;
        }
    }

    /// <summary>
    ///     A database over one connection the test has prepared, which it hands to every operation:
    ///     for a command builder that sessions refuse to use on a <see cref="RecordingDbConnection"/>.
    /// </summary>
    internal sealed class SingleConnectionDatabase(ICommandBuilder commandBuilder, RecordingDbConnection connection)
        : BaseDatabase(commandBuilder, new DatabaseOptions(), NullLogger.Instance)
    {
        /// <summary>What the operations sent.</summary>
        public List<RecordingDbCommand> Commands => connection.Commands;

        /// <summary>The columns of the empty result set a reader command returns.</summary>
        public DataTable ReaderShape { set => connection.ReaderShape = value; }

        protected override Task<DbConnection> CreateConnection() => Task.FromResult<DbConnection>(connection);
    }

    internal sealed class RecordingTransaction(DbConnection connection) : DbTransaction
    {
        public override IsolationLevel IsolationLevel => IsolationLevel.ReadCommitted;
        protected override DbConnection DbConnection => connection;
        public override void Commit() { }
        public override void Rollback() { }
    }

    /// <summary>
    ///     A command builder that implements <see cref="ICommandBuilder"/> without deriving from
    ///     <see cref="RelationalCommandBuilder"/>: everything is forwarded to one that does.
    /// </summary>
    public class ForeignCommandBuilder : DispatchProxy
    {
        private object target = null!;

        internal static ICommandBuilder Around(ICommandBuilder target)
        {
            var proxy = Create<ICommandBuilder, ForeignCommandBuilder>();
            ((ForeignCommandBuilder)(object)proxy).target = target;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            try
            {
                return targetMethod!.Invoke(target, args);
            }
            catch (TargetInvocationException exception)
            {
                ExceptionDispatchInfo.Throw(exception.InnerException!);
                throw;
            }
        }
    }

    /// <summary>A provider written before table views: it changes statements by type only.</summary>
    internal sealed class TypeStatementOverrides : TestProviderCommandBuilder
    {
        public override TextStatement GetTableExistsStatement(Type type) => base.GetTableExistsStatement(type);
        public override TextStatement GetDropTableStatement(Type type) => base.GetDropTableStatement(type);
        public override TextStatement GetCreateTableStatement(Type type) => base.GetCreateTableStatement(type);
        public override TextStatement GetInsertStatement(Type type) => base.GetInsertStatement(type);
        public override TextStatement GetUpdateStatement(Type type) => base.GetUpdateStatement(type);
        public override TextStatement GetUpdateColumnStatement(Type type, string columnName) => base.GetUpdateColumnStatement(type, columnName);
        public override TextStatement GetDeleteStatement(Type type) => base.GetDeleteStatement(type);
        public override TextStatement GetQueryStatement(Type type) => base.GetQueryStatement(type);
        public override TextStatement GetQueryStatement(Type type, Type paramType) => base.GetQueryStatement(type, paramType);
        public override TextStatement GetQueryByKeyStatement(Type type) => base.GetQueryByKeyStatement(type);
        public override TextStatement GetQueryByKeysStatement(Type type, IEnumerable<object> values) => base.GetQueryByKeysStatement(type, values);
    }

    internal sealed class InsertByTypeOnly : TestProviderCommandBuilder
    {
        public int Calls { get; private set; }

        public override TextStatement GetInsertStatement(Type type)
        {
            ++Calls;
            return base.GetInsertStatement(type);
        }
    }

    internal sealed class InsertByBoth : TestProviderCommandBuilder
    {
        public override TextStatement GetInsertStatement(Type type) => base.GetInsertStatement(type);

        public override TextStatement GetInsertStatement(Descriptors.TableDescriptor table)
        {
            var statement = base.GetInsertStatement(table);
            statement.Text += " /*both*/";
            return statement;
        }
    }

    //Takes the bulk insert over by implementing the interface again: it has no table to be told.
    internal sealed class OwnBulkInsert : TestProviderCommandBuilder, ICommandBuilder
    {
        public new Task BulkInsert<TIn>(DbConnection connection, IEnumerable<TIn> items, DatabaseOptions options, CancellationToken cancellationToken, DbTransaction? transaction = null)
            => Task.CompletedTask;
    }
}
