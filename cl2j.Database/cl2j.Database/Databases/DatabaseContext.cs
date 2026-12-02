using System.Data.Common;
using System.Runtime.CompilerServices;
using cl2j.Database.CommandBuilders;
using Microsoft.Extensions.Logging;

namespace cl2j.Database.Databases
{
    /// <summary>
    ///     What a database registered through dependency injection hands to the connections it
    ///     opens: the command builder, the options and the logger it was built with.
    /// </summary>
    /// <remarks>
    ///     This is what makes two configurations coexist. The <c>DbConnection</c> extensions
    ///     (<c>Insert</c>, <c>Query</c>, <c>BulkInsert</c>...) used to find all three in static
    ///     state, so every connection in the process saw the same ones. A connection that
    ///     <see cref="IDatabase.CreateConnection"/> opened now carries its own, and the extensions
    ///     read them from it. A connection that did not come from such a database has no context
    ///     and falls back to the static state, as before.
    /// </remarks>
    internal sealed record DatabaseContext(ICommandBuilder CommandBuilder, DatabaseOptions Options, ILogger Logger);

    /// <summary>
    ///     Reads the configuration a connection was opened with. For provider packages; application
    ///     code has no use for it.
    /// </summary>
    public static class DatabaseConnectionContext
    {
        //Weak, so tracking a connection never keeps it alive: the entry goes when the connection
        //is collected.
        private static readonly ConditionalWeakTable<DbConnection, DatabaseContext> Contexts = new();

        internal static void Attach(DbConnection connection, DatabaseContext context)
            => Contexts.AddOrUpdate(connection, context);

        internal static bool TryGetDatabaseContext(this DbConnection connection, out DatabaseContext context)
            => Contexts.TryGetValue(connection, out context!);

        /// <summary>
        ///     The options of the database that opened <paramref name="connection"/>, or the static
        ///     fallback when the connection did not come from a database registered through
        ///     dependency injection.
        /// </summary>
        public static DatabaseOptions GetDatabaseOptions(this DbConnection connection)
        {
            ArgumentNullException.ThrowIfNull(connection);

            if (connection.TryGetDatabaseContext(out var context))
                return context.Options;

#pragma warning disable CS0618 // The fallback for a connection with no context is the obsolete static state.
            return ConnectionExtensions.DatabaseOptions;
#pragma warning restore CS0618
        }
    }
}
