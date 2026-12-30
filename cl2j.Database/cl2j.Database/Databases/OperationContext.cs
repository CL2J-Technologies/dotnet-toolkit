using System.Data;
using System.Data.Common;
using System.Runtime.CompilerServices;
using cl2j.Database.CommandBuilders;
using Microsoft.Extensions.Logging;

namespace cl2j.Database.Databases
{
    /// <summary>
    ///     What an operation runs with, handed to it by its caller: the connection and the transaction
    ///     every command goes to, the command builder that writes the statements, and the options and
    ///     logger the trace goes to.
    /// </summary>
    /// <remarks>
    ///     A database and its sessions make their own from their configuration, so an operation never
    ///     looks the command builder up from the connection (see issue #201).
    /// </remarks>
    internal sealed record OperationContext(DbConnection Connection, DbTransaction? Transaction, ICommandBuilder CommandBuilder, DatabaseOptions Options, ILogger Logger)
    {
        /// <summary>
        ///     Runs before each operation, in place of opening a closed connection. <c>null</c> opens
        ///     it, for a connection the database made itself; a caller that owns the state of its
        ///     connection gives a check of its own.
        /// </summary>
        public Func<CancellationToken, Task>? BeforeOperation { get; init; }

        /// <summary>
        ///     Whether the database opened the connection for this operation alone, so that nothing but an
        ///     ambient transaction can be on it.
        /// </summary>
        public bool OpenedForThisCall { get; init; }

        /// <summary>Whether the connection is one the database opened and closes itself.</summary>
        public bool OwnsConnection { get; init; }

        /// <summary>
        ///     Whether an operation that failed may be run again, outside an ambient transaction: the
        ///     connection was opened for it alone, or it is that of a session on a server that writes
        ///     nothing more in a transaction an error ended. Elsewhere the connection may be in a
        ///     transaction the library was not told of, and a second run would write outside it.
        /// </summary>
        public bool CanRunAgain => Transaction is null && (OpenedForThisCall
            || (OwnsConnection && CommandBuilder is RelationalCommandBuilder { RefusesStatementsInAFailedTransaction: true }));

        /// <summary>Runs <see cref="BeforeOperation"/>, or opens the connection when it is closed.</summary>
        public Task Prepare(CancellationToken cancellationToken)
            => BeforeOperation?.Invoke(cancellationToken) ?? TableOperations.EnsureConnectionOpen(Connection, cancellationToken);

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

        /// <summary>
        ///     Writes an interpolated text to the logger, at the trace level of the options. The text is
        ///     only built, and its values only formatted, when the logger takes that level.
        /// </summary>
        public void Trace([InterpolatedStringHandlerArgument("")] ref TraceText text)
        {
            if (text.Enabled)
                Trace(text.ToStringAndClear());
        }
    }
}
