using System.Data.Common;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace cl2j.Database.SqlServer
{
    public class SqlServerDatabase : BaseDatabase
    {
        private readonly string connectionString;

        /// <summary>
        ///     A database that takes its configuration from the process-wide static state: the
        ///     command builder registered with <c>Register()</c>, and the static logger and options
        ///     for the <c>DbConnection</c> extensions.
        /// </summary>
        public SqlServerDatabase(string connectionString, DatabaseOptions options, ILogger logger)
            : base(options, logger)
        {
            this.connectionString = connectionString;
        }

        /// <summary>
        ///     A database that carries its own command builder, options and logger, which is how
        ///     <c>AddSqlServerDatabase</c> builds it. The connections it opens carry them too.
        /// </summary>
        public SqlServerDatabase(string connectionString, DatabaseOptions options, ILogger logger, ICommandBuilder commandBuilder)
            : base(commandBuilder, options, logger)
        {
            this.connectionString = connectionString;
        }

        public override async Task<DbConnection> CreateConnection()
        {
            var connection = new SqlConnection(connectionString);
            await connection.OpenAsync();
            return Attach(connection);
        }
    }
}
