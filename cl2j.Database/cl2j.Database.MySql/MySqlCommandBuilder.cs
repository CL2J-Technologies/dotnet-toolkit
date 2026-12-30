using System.Data;
using System.Data.Common;
using System.Runtime.ExceptionServices;
using System.Text;
using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Descriptors;
using cl2j.Database.Exceptions;
using cl2j.Database.Keys;
using MySqlConnector;

namespace cl2j.Database.MySql
{
    /// <summary>
    ///     The MySQL command builder, on <see cref="RelationalCommandBuilder"/>.
    ///
    ///     <para>
    ///     Requires MySQL 8.0.13 or later: a Guid key is declared <c>DEFAULT (UUID())</c>, and
    ///     expression defaults arrived in 8.0.13.
    ///     </para>
    ///
    ///     <para>
    ///     Bulk insert has two strategies, chosen by the connection string and both all-or-nothing:
    ///     <see cref="MySqlBulkCopy"/> (<c>LOAD DATA LOCAL INFILE</c>) when it says
    ///     <c>AllowLoadLocalInfile=true</c> and not <c>NoBackslashEscapes=true</c>, otherwise multi-row
    ///     <c>INSERT</c> statements. See <see cref="WriteBulkAsync"/>.
    ///     </para>
    ///
    ///     <para>
    ///     Derive from it to serve a related engine: override what differs and register the class with
    ///     <c>services.AddMySqlDatabase&lt;TBuilder&gt;(...)</c>.
    ///     </para>
    /// </summary>
    public class MySqlCommandBuilder : RelationalCommandBuilder
    {
        /// <summary>
        ///     Rows per statement when bulk insert falls back to a multi-row INSERT: 1000 by default,
        ///     at least 1. MySqlConnector substitutes parameters client-side, so the bound is
        ///     <c>max_allowed_packet</c> (64 MB by default), not a parameter count: a server with a
        ///     smaller one, or very wide rows, calls for fewer.
        /// </summary>
        protected virtual int InsertBatchRows => 1000;

        /// <inheritdoc />
        public override bool Support(DbConnection connection)
        {
            return connection is MySqlConnection;
        }

        //What MySqlConnector reads after the @: of ASCII, letters, digits, _ $ and the dot; any
        //other character, except white space in first place.
        /// <inheritdoc />
        protected override bool IsParameterName(string name)
            => name.Length > 0 && !char.IsWhiteSpace(name[0])
                && name.All(c => !char.IsAscii(c) || char.IsAsciiLetterOrDigit(c) || c is '_' or '$' or '.');

        //MySQL calls a database what SQL Server calls a schema: a type that names no schema lives in
        //the database of the connection.
        /// <inheritdoc />
        protected override string CurrentSchemaExpression => "DATABASE()";

        //More than one row where one value is wanted: the server fails the statement.
        private const string FailedCheck = "(SELECT 1 UNION ALL SELECT 2)";

        //What LAST_INSERT_ID holds when InsertIfNotExists found the row. A row added leaves 0, or the number
        //the server gave a column outside the key: never this one, the largest there is.
        private const string Found = "18446744073709551615";

        /// <summary>
        ///     <c>INSERT ... ON DUPLICATE KEY UPDATE</c>, matched on the primary key only: MySQL cannot
        ///     choose the index. A duplicate found on another unique index fails the statement instead
        ///     of writing over that row.
        /// </summary>
        /// <exception cref="NotSupportedException">The match is not the primary key.</exception>
        public override TextStatement GetUpsertStatement(UpsertDescriptor upsert)
        {
            ArgumentNullException.ThrowIfNull(upsert);

            var set = string.Concat(upsert.Update.Select(c => $", {c.NameFormatted}={FormatParameterName(c.ParameterName)}"));

            return new TextStatement { TableDescriptor = upsert.Table, Text = GetInsertOnKeyText(upsert, string.Empty) + set };
        }

        /// <summary>
        ///     The same, with no column to update. <c>LAST_INSERT_ID</c> is set when the row was found,
        ///     so that the statement answers a row only for one that was added.
        /// </summary>
        /// <exception cref="NotSupportedException">The match is not the primary key.</exception>
        public override TextStatement GetInsertIfNotExistsStatement(UpsertDescriptor upsert)
        {
            ArgumentNullException.ThrowIfNull(upsert);

            return new TextStatement
            {
                TableDescriptor = upsert.Table,
                Text = "DO LAST_INSERT_ID(0);" + GetInsertOnKeyText(upsert, $" AND LAST_INSERT_ID({Found})>0")
                    + $";SELECT 1 FROM DUAL WHERE LAST_INSERT_ID()<>{Found}"
            };
        }

        //MySQL has its own error for a deadlock, and rolls the statement back whole.
        internal override RunAgain RunAgainAfter(DbException error)
            => error is MySqlException { Number: 1213 } ? RunAgain.Again : RunAgain.Never;

        //The check that no other unique index was met answers as a subquery of several rows does. A
        //row found by its key that takes the value of another is the duplicate the server reports.
        internal override DatabaseException? UpsertFailure(DbException error, TableDescriptor table)
            => error is MySqlException { Number: 1242 or 1062 }
                ? new DatabaseException($"'{table.Name}': another unique index already holds a value of the row, so it was not written.", error)
                : null;

        //The insert, up to the assignment that fails unless the row found has the key of the call.
        private string GetInsertOnKeyText(UpsertDescriptor upsert, string alsoWhenFound)
        {
            if (!upsert.MatchesKey)
                throw new NotSupportedException("Upsert and InsertIfNotExists on MySQL match the primary key only: MySQL cannot choose the index"
                    + " a duplicate is found on, so another match could write over a row other than the one asked for.");

            var columns = string.Join(',', upsert.Insert.Select(c => c.NameFormatted));
            var values = string.Join(',', upsert.Insert.Select(c => FormatParameterName(c.ParameterName)));
            var sameKey = string.Join(" AND ", upsert.Match.Select(c => $"{c.NameFormatted}={FormatParameterName(c.ParameterName)}"));
            var key = upsert.Match[0].NameFormatted;

            return $"INSERT INTO {upsert.Table.NameFormatted} ({columns}) VALUES ({values}) ON DUPLICATE KEY UPDATE"
                + $" {key}=IF({sameKey}{alsoWhenFound}, {key}, {FailedCheck})";
        }

        /// <inheritdoc />
        protected override string QuoteIdentifier(string name)
        {
            //A backtick inside a name is escaped by doubling it.
            return "`" + name.Replace("`", "``", StringComparison.Ordinal) + "`";
        }

        //LAST_INSERT_ID() is a BIGINT UNSIGNED, which MySqlConnector hands back as a ulong; the core
        //converts the identity to the type the caller asked for.
        /// <inheritdoc />
        protected override string GetIdentityRetrieval(TableDescriptor table, ColumnDescriptor identity)
        {
            return ";SELECT LAST_INSERT_ID()";
        }

        //MySQL has no DEFAULT VALUES: an empty column list and an empty row say the same.
        /// <inheritdoc />
        protected override string InsertDefaultsClause => "() VALUES ()";

        /// <inheritdoc />
        protected override string IdentityKeyDeclaration => " AUTO_INCREMENT PRIMARY KEY";

        /// <inheritdoc />
        protected override string GuidKeyDeclaration => " DEFAULT (UUID()) PRIMARY KEY";

        //A JSON property without a length is the native json type, which validates on write and
        //normalises the text (key order, whitespace).
        /// <inheritdoc />
        protected override string GetJsonColumnType(ColumnAttribute attribute)
        {
            return attribute.Length <= 0 ? "json" : $"varchar({attribute.Length})";
        }

        //FormatDecimal takes an attribute, its 6.7 signature: it is given the precision and scale
        //the column carries, not the ones on the property.
        private static ColumnAttribute DecimalSettings(ColumnDescriptor column)
            => new() { Length = column.Length, Decimals = column.Decimals };

        /// <summary>
        ///     The SQL Server mapping, translated. The differences that matter to a caller:
        ///     <list type="bullet">
        ///         <item><c>string</c> without a length is <c>longtext</c>: MySQL has no
        ///         <c>varchar(max)</c>. A <c>varchar(n)</c> counts against the 65,535-byte row limit
        ///         at four bytes per character in utf8mb4.</item>
        ///         <item><c>DateTimeOffset</c> is <c>datetime(6)</c> holding UTC: MySQL has no type
        ///         that keeps the offset.</item>
        ///         <item><c>Guid</c> is <c>char(36)</c>, the form MySqlConnector reads back as a
        ///         Guid by default.</item>
        ///         <item>Temporal types carry six fractional digits; .NET has seven.</item>
        ///     </list>
        /// </summary>
        protected override string? MapClrType(Type type, ColumnDescriptor column)
        {
            if (type.IsEnum)
                return "int";
            if (type == typeof(bool))
                return "tinyint(1)";
            //Signed tinyint reads back as sbyte, which would not unbox to byte.
            if (type == typeof(byte))
                return "tinyint unsigned";
            if (type == typeof(short))
                return "smallint";
            if (type == typeof(int))
                return "int";
            if (type == typeof(long))
                return "bigint";
            if (type == typeof(double))
                return "double";
            //Not float: MySQL sends a FLOAT as text with six significant digits (16777216 reads back as
            //16777200) and refuses float.MaxValue as out of range. A double column holds every float exactly.
            if (type == typeof(float))
                return "double";
            if (type == typeof(decimal))
                return FormatDecimal(DecimalSettings(column));
            if (type == typeof(Guid))
                return "char(36)";
            if (type == typeof(string))
                return column.Length > 0 ? $"varchar({column.Length})" : "longtext";
            if (type == typeof(byte[]))
                return column.Length > 0 ? $"varbinary({column.Length})" : "longblob";
            if (type == typeof(DateTimeOffset) || type == typeof(DateTime))
                return "datetime(6)";
            if (type == typeof(DateOnly))
                return "date";
            if (type == typeof(TimeOnly) || type == typeof(TimeSpan))
                return "time(6)";
            if (type == typeof(char))
                return "char(1)";

            return null;
        }

        /// <summary>
        ///     Two strategies, chosen by the connection string, and the same outcome from both: the
        ///     rows are all written or none is. Nothing is written for an empty input.
        ///
        ///     <para>
        ///     With <c>AllowLoadLocalInfile=true</c>, <see cref="MySqlBulkCopy"/>: it streams the
        ///     rows through <c>LOAD DATA LOCAL INFILE</c>, the fast path. It needs the server to
        ///     allow it too (<c>local_infile=ON</c>, off by default since MySQL 8.0). <c>LOCAL</c>
        ///     makes the server treat a duplicate key as <c>IGNORE</c>: the row is skipped with a
        ///     warning rather than failing the load. <c>MySqlBulkCopy</c> then throws on the row
        ///     count.
        ///     </para>
        ///
        ///     <para>
        ///     Otherwise, multi-row <c>INSERT</c> statements of <see cref="InsertBatchRows"/> rows:
        ///     slower, but it needs no server setting, and a duplicate fails the statement.
        ///     </para>
        ///
        ///     <para>
        ///     <c>NoBackslashEscapes=true</c> (the connection string option for a server in
        ///     <c>NO_BACKSLASH_ESCAPES</c> mode) selects the <c>INSERT</c> statements even with
        ///     <c>AllowLoadLocalInfile=true</c>: <see cref="MySqlBulkCopy"/> writes its escape character
        ///     into the <c>LOAD DATA</c> statement as the literal <c>'\\'</c>, which that mode reads as two
        ///     characters, and the server refuses it (<c>Field separator argument is not what is
        ///     expected</c>). The driver has no setting for it, in version 3 either.
        ///     </para>
        ///
        ///     <para>
        ///     Neither is atomic on its own (the load keeps the rows around a skipped duplicate, and
        ///     each INSERT statement commits by itself). When the caller passes no transaction this
        ///     method opens one and rolls it back on failure, which gives MySQL the all-or-nothing
        ///     behaviour of <c>SqlBulkCopy</c>. A caller's transaction is used as is.
        ///     </para>
        /// </summary>
        /// <param name="write">The connection, the table, the columns, the rows and the timeout.</param>
        /// <param name="cancellationToken">Cancellation of the write.</param>
        protected override async Task WriteBulkAsync(BulkWrite write, CancellationToken cancellationToken)
        {
            var mySqlConnection = write.Connection as MySqlConnection ?? throw new DatabaseException($"MySqlConnection required. '{write.Connection.GetType().Name}' received.");

            if (!write.Rows.HasRows)
                return;

            if (write.Transaction is not null)
            {
                await WriteRowsAsync(mySqlConnection, write, write.Transaction as MySqlTransaction, cancellationToken);
                return;
            }

            //Disposing a transaction that was not committed rolls it back.
            await using var own = await mySqlConnection.BeginTransactionAsync(cancellationToken);
            await WriteRowsAsync(mySqlConnection, write, own, cancellationToken);
            await own.CommitAsync(cancellationToken);
        }

        private Task WriteRowsAsync(MySqlConnection connection, BulkWrite write, MySqlTransaction? transaction, CancellationToken cancellationToken)
        {
            var builder = new MySqlConnectionStringBuilder(connection.ConnectionString);
            //The option, not the mode of the session: it is what the driver is told to escape by, so
            //it is known without a round trip, and it must agree with the server for any statement to
            //store what it was given.
            return builder.AllowLoadLocalInfile && !builder.NoBackslashEscapes
                ? BulkCopyAsync(connection, transaction, write, cancellationToken)
                : BatchedInsertAsync(connection, transaction, write, cancellationToken);
        }

        private static async Task BulkCopyAsync(MySqlConnection connection, MySqlTransaction? transaction, BulkWrite write, CancellationToken cancellationToken)
        {
            var bulkCopy = new MySqlBulkCopy(connection, transaction)
            {
                DestinationTableName = write.Table.NameFormatted,
                BulkCopyTimeout = write.TimeoutSeconds,
            };

            //By name: without mappings MySqlBulkCopy maps by ordinal against the table, which is off
            //by one as soon as an AUTO_INCREMENT key is left out. The destination name is the
            //unquoted column name.
            foreach (var column in write.Columns)
                bulkCopy.ColumnMappings.Add(new MySqlBulkCopyColumnMapping(write.Rows.GetOrdinal(column.Name), column.Name));

            //MySqlConnector breaks the connection when its source throws, and wraps what it threw. So
            //the source does not throw to it: the load is given the rows up to the failure, and the
            //failure is thrown once the load is over. The transaction undoes those rows. A
            //cancellation is such a failure: the source is read no further.
            ExceptionDispatchInfo? failure = null;
            MySqlBulkCopyResult? result = null;
            try
            {
                //MySqlBulkCopy compares the rows sent with the rows inserted and throws on a
                //mismatch, so a skipped duplicate is not silent.
                result = await bulkCopy.WriteToServerAsync(UntilFailure(write.Rows, e => failure = e, cancellationToken), write.Columns.Count, cancellationToken);
            }
            catch (Exception) when (failure is not null)
            {
                //The rows before the failure may be refused too: the source's failure is the cause.
            }

            failure?.Throw();

            //LOAD DATA LOCAL runs with IGNORE: what an INSERT would refuse (a value too long, a
            //value out of range, NaN) is stored changed, and reported only as a warning. Refuse it
            //here, as the INSERT path and SqlBulkCopy do; the transaction is rolled back.
            var warnings = result!.Warnings.Where(w => !string.Equals(w.Level, "Note", StringComparison.OrdinalIgnoreCase)).ToList();
            if (warnings.Count > 0)
                throw new DatabaseException($"MySqlBulkCopy into {write.Table.NameFormatted} raised {warnings.Count} warning(s), first: {warnings[0].Message}");
        }

        //The rows as MySqlBulkCopy takes them from a DataTable: one row, filled again for each.
        private static IEnumerable<DataRow> UntilFailure(DbDataReader rows, Action<ExceptionDispatchInfo> failed, CancellationToken cancellationToken)
        {
            using var table = new DataTable();
            for (var i = 0; i < rows.FieldCount; ++i)
                table.Columns.Add(rows.GetName(i), typeof(object));

            var row = table.NewRow();
            while (Next())
            {
                for (var i = 0; i < rows.FieldCount; ++i)
                    row[i] = rows.GetValue(i);

                yield return row;
            }

            bool Next()
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return rows.Read();
                }
                catch (Exception exception)
                {
                    failed(ExceptionDispatchInfo.Capture(exception));
                    return false;
                }
            }
        }

        private async Task BatchedInsertAsync(MySqlConnection connection, MySqlTransaction? transaction, BulkWrite write, CancellationToken cancellationToken)
        {
            var batchRows = InsertBatchRows;
            if (batchRows < 1)
                throw new DatabaseException($"'{GetType().Name}.{nameof(InsertBatchRows)}' must be at least 1: it is {batchRows}.");

            var rows = write.Rows;
            var head = $"INSERT INTO {write.Table.NameFormatted} ({string.Join(',', write.Columns.Select(c => c.NameFormatted))}) VALUES ";
            var ordinals = write.Columns.Select(c => rows.GetOrdinal(c.Name)).ToArray();

            //One statement for each batch: only the rows of the batch being sent are held.
            while (await rows.ReadAsync(cancellationToken))
            {
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandTimeout = write.TimeoutSeconds;

                var sb = new StringBuilder(head);
                var r = 0;
                do
                {
                    if (r > 0)
                        sb.Append(',');
                    sb.Append('(');
                    for (var c = 0; c < ordinals.Length; c++)
                    {
                        if (c > 0)
                            sb.Append(',');
                        var name = $"r{r}c{c}";
                        sb.Append('@').Append(name);
                        command.Parameters.AddWithValue(name, rows.GetValue(ordinals[c]));
                    }
                    sb.Append(')');
                }
                while (++r < batchRows && await rows.ReadAsync(cancellationToken));

                command.CommandText = sb.ToString();
                await command.ExecuteNonQueryAsync(cancellationToken);
            }
        }
    }
}
