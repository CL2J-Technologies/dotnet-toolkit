using System.Data.Common;
using System.Runtime.CompilerServices;

namespace cl2j.Database.Databases
{
    /// <summary>
    ///     Which connections a bulk insert is writing on. A provider reads the rows from the caller's
    ///     items while it writes, so that code of the caller runs in the middle of the write: a command
    ///     sent on the same connection from there is refused by the server or by the driver, and with
    ///     SQL Server waits forever. Every operation of the library asks before it sends one.
    /// </summary>
    internal static class BulkWriteGuard
    {
        private const string Refusal = "A bulk insert is writing on this connection; the source should read its data first or use another connection.";

        //Weak, so that a mark never keeps a connection alive.
        private static readonly ConditionalWeakTable<DbConnection, object> Writing = new();
        private static readonly object Mark = new();

        public static bool IsWriting(DbConnection connection) => Writing.TryGetValue(connection, out _);

        /// <exception cref="InvalidOperationException">A bulk insert is writing on the connection.</exception>
        public static void ThrowIfWriting(DbConnection connection)
        {
            if (IsWriting(connection))
                throw Refused();
        }

        /// <summary>Marks the connection until the scope returned is disposed.</summary>
        /// <exception cref="InvalidOperationException">A bulk insert is writing on the connection.</exception>
        public static Scope Enter(DbConnection connection)
        {
            if (!Writing.TryAdd(connection, Mark))
                throw Refused();

            return new Scope(connection);
        }

        public static InvalidOperationException Refused() => new(Refusal);

        internal readonly struct Scope(DbConnection connection) : IDisposable
        {
            public void Dispose() => Writing.Remove(connection);
        }
    }
}
