using System.Data.Common;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace cl2j.Database.PostgreSql
{
    public class PostgreSqlDatabase : BaseDatabase
    {
        private readonly string connectionString;

        /// <summary>
        ///     A database with its own command builder, options and logger, which is how
        ///     <c>AddPostgreSqlDatabase</c> builds it.
        /// </summary>
        public PostgreSqlDatabase(string connectionString, DatabaseOptions options, ILogger logger, ICommandBuilder commandBuilder)
            : base(commandBuilder, options, logger)
        {
            this.connectionString = connectionString;
        }

        protected override async Task<DbConnection> CreateConnection()
        {
            var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync();
            return connection;
        }
    }
}
