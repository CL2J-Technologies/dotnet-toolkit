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
        ///     A database with its own command builder, options and logger, which is how
        ///     <c>AddSqlServerDatabase</c> builds it.
        /// </summary>
        public SqlServerDatabase(string connectionString, DatabaseOptions options, ILogger logger, ICommandBuilder commandBuilder)
            : base(commandBuilder, options, logger)
        {
            this.connectionString = connectionString;
        }

        protected override async Task<DbConnection> CreateConnection()
        {
            var connection = new SqlConnection(connectionString);
            await connection.OpenAsync();
            return connection;
        }
    }
}
