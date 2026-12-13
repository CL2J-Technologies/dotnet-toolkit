using System.Data;
using System.Data.Common;
using cl2j.Database.CommandBuilders;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace cl2j.Database.Databases
{
    /// <summary>
    ///     What an operation runs with, handed to it by its caller: the connection and the transaction
    ///     every command goes to, the command builder that writes the statements, and the options and
    ///     logger the trace goes to.
    /// </summary>
    /// <remarks>
    ///     A database and its table views make their own from their configuration, so the operation
    ///     never looks the command builder up from the connection (see issue #201). Only a connection
    ///     the caller passed to a <c>DbConnection</c> extension is asked for its configuration, with
    ///     <see cref="Of"/>.
    /// </remarks>
    internal sealed record OperationContext(DbConnection Connection, DbTransaction? Transaction, ICommandBuilder CommandBuilder, DatabaseOptions Options, ILogger Logger)
    {
        /// <summary>
        ///     Runs before each operation, in place of opening a closed connection. <c>null</c> opens
        ///     it, as the <c>DbConnection</c> extensions always have; a caller that owns the state of its
        ///     connection gives a check of its own.
        /// </summary>
        public Func<CancellationToken, Task>? BeforeOperation { get; init; }

        /// <summary>
        ///     The context of a connection: the configuration of the database that opened it, else the
        ///     process-wide static one, as the <c>DbConnection</c> extensions have always resolved it.
        /// </summary>
        public static OperationContext Of(DbConnection connection, DbTransaction? transaction)
        {
            if (connection.TryGetDatabaseContext(out var context))
                return new(connection, transaction, context.CommandBuilder, context.Options, context.Logger);

#pragma warning disable CS0618 // The fallback for a connection with no context is the obsolete static state.
            return new(connection, transaction, CommandBuilderFactory.GetCommandBuilder(connection), ConnectionExtensions.DatabaseOptions, ConnectionExtensions.Logger ?? NullLogger.Instance);
#pragma warning restore CS0618
        }

        /// <summary>Runs <see cref="BeforeOperation"/>, or opens the connection when it is closed.</summary>
        public Task Prepare(CancellationToken cancellationToken)
            => BeforeOperation?.Invoke(cancellationToken) ?? ConnectionExtensions.EnsureConnectionOpen(Connection, cancellationToken);

        /// <summary>
        ///     A command of <paramref name="sql"/> on the connection, in the transaction. Every command
        ///     of an operation is made here.
        /// </summary>
        /// <exception cref="InvalidOperationException">A bulk insert is writing on the connection.</exception>
        public DbCommand CreateCommand(string sql)
        {
            BulkWriteGuard.ThrowIfWriting(Connection);

            var command = Connection.CreateCommand();
            command.Transaction = Transaction;
            command.CommandText = sql;
            command.CommandType = CommandType.Text;
            return command;
        }

        /// <summary>Writes <paramref name="text"/> to the logger, at the trace level of the options.</summary>
        public void Trace(string text) => Logger.Log(Options.TraceLevel, text);
    }
}
