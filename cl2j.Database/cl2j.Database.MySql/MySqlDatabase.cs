using System.Data.Common;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
using Microsoft.Extensions.Logging;
using MySqlConnector;

namespace cl2j.Database.MySql
{
    /// <summary>
    ///     <see cref="IDatabase"/> over MySQL 8.0.13 or later, through MySqlConnector. Register it
    ///     with <c>services.AddMySqlDatabase(...)</c>.
    ///
    ///     <para>
    ///     In the connection string, add <c>AllowLoadLocalInfile=true</c> to make bulk inserts use
    ///     <c>MySqlBulkCopy</c> (the server needs <c>local_infile=ON</c> too); without it they use
    ///     batched multi-row <c>INSERT</c> statements, which they also use when it says
    ///     <c>NoBackslashEscapes=true</c> (for a server in <c>NO_BACKSLASH_ESCAPES</c> mode).
    ///     </para>
    /// </summary>
    public class MySqlDatabase : BaseDatabase
    {
        private readonly string connectionString;

        /// <summary>
        ///     A database with its own command builder, options and logger, which is how
        ///     <c>AddMySqlDatabase</c> builds it.
        /// </summary>
        public MySqlDatabase(string connectionString, DatabaseOptions options, ILogger logger, ICommandBuilder commandBuilder)
            : base(commandBuilder, options, logger)
        {
            this.connectionString = connectionString;
        }

        /// <inheritdoc />
        protected override async Task<DbConnection> CreateConnection()
        {
            var connection = new MySqlConnection(connectionString);
            await connection.OpenAsync();
            return connection;
        }
    }
}
