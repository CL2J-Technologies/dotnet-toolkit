using System.Data.Common;
using System.Globalization;
using System.Numerics;
using System.Text;
using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Descriptors;
using cl2j.Database.Exceptions;
using cl2j.Database.Helpers;
using cl2j.Database.Keys;
using Microsoft.Data.SqlClient;

namespace cl2j.Database.SqlServer
{
    /// <summary>
    ///     The SQL Server command builder, on <see cref="RelationalCommandBuilder"/>. Derive from it
    ///     to serve a related engine: override what differs and register the class with
    ///     <c>services.AddSqlServerDatabase&lt;TBuilder&gt;(...)</c>.
    /// </summary>
    public class SqlServerCommandBuilder : RelationalCommandBuilder
    {
        /// <inheritdoc />
        public override bool Support(DbConnection connection)
        {
            return connection is SqlConnection;
        }

        /// <summary>
        ///     The text of <c>GetQueryStatement</c> with <c>TOP (1)</c>, so that the server sends one row
        ///     of those that match. A text written by an override is left as it is.
        /// </summary>
        public override TextStatement GetQuerySingleStatement(TableDescriptor table, Type paramType)
        {
            var statement = base.GetQuerySingleStatement(table, paramType);
            if (statement.Text != base.GetQueryStatement(table, paramType).Text)
                return statement;

            //A new one: an override may give the same statement to every caller.
            var single = new TextStatement
            {
                TableDescriptor = statement.TableDescriptor,
                Text = "SELECT TOP (1) " + statement.Text["SELECT ".Length..]
            };
            foreach (var parameter in statement.Parameters)
                single.Parameters.Add(parameter);

            return single;
        }

        /// <summary>
        ///     The <c>SELECT</c> of <c>QueryKeys</c>. SQL Server keeps a plan for each number of
        ///     parameters, so beyond sixteen keys the list is rounded up by repeating its last key,
        ///     which changes no row: at most an eighth more parameters than keys,
        ///     never above <see cref="RelationalCommandBuilder.MaxKeysPerStatement"/>.
        /// </summary>
        public override TextStatement GetQueryByKeysStatement(TableDescriptor table, IEnumerable<object> values)
        {
            ArgumentNullException.ThrowIfNull(values);

            List<object> keys = [.. values];
            var length = PaddedLength(keys.Count);
            while (keys.Count < length)
                keys.Add(keys[^1]);

            return base.GetQueryByKeysStatement(table, keys);
        }

        //Up to 16 keys as they are, then eight lengths between a power of two and the next: at most an
        //eighth of parameters more than asked, and 72 statements per table up to 2,000 keys.
        private int PaddedLength(int count)
        {
            if (count <= 16)
                return count;

            var step = (int)BitOperations.RoundUpToPowerOf2((uint)count) / 16;
            var length = Math.Min((count + step - 1) / step * step, MaxKeysPerStatement);

            //A caller of its own may give more keys than one statement takes.
            return Math.Max(length, count);
        }

        //The server compares parameter names by its collation, which takes more for one than case:
        //a width, a kana, a character that weighs nothing. Not everything a collation folds is here
        //(ß and ss stay apart): a database that folds names so refuses two columns named that way.
        private static readonly StringComparer ParameterNames = StringComparer.Create(CultureInfo.InvariantCulture,
            CompareOptions.IgnoreCase | CompareOptions.IgnoreKanaType | CompareOptions.IgnoreWidth);

        /// <inheritdoc />
        protected override bool IsParameterName(string name) => SqlServerParameterNames.IsValid(name);

        /// <inheritdoc />
        protected override StringComparer ParameterNameComparer => ParameterNames;

        //dbo is what SQL Server puts a table in when the type names no schema.
        /// <inheritdoc />
        protected override string? DefaultSchemaName => "dbo";

        /// <summary>
        ///     <c>;SELECT CAST(SCOPE_IDENTITY() AS bigint)</c> for a <c>long</c> key, nullable or not,
        ///     and <c>AS int</c> for any other. A derived provider that reads back a key that is not an
        ///     integer, or an integer of another size, must override this.
        /// </summary>
        /// <param name="table">The table inserted into.</param>
        /// <param name="identity">The key to read back.</param>
        protected override string GetIdentityRetrieval(TableDescriptor table, ColumnDescriptor identity)
        {
            //SCOPE_IDENTITY returns numeric(38,0); cast it back to the type the caller declared
            //so ExecuteScalar hands over an int rather than a decimal.
            var type = Nullable.GetUnderlyingType(identity.StoredType) ?? identity.StoredType;
            var cast = type == typeof(long) ? "bigint" : "int";
            return $";SELECT CAST(SCOPE_IDENTITY() AS {cast})";
        }

        /// <summary>
        ///     <see cref="SqlBulkCopy"/>: all the rows or none. Outside any transaction the copy has
        ///     one of its own.
        /// </summary>
        /// <param name="write">The connection, the table, the columns, the rows and the timeout.</param>
        /// <param name="cancellationToken">Cancellation of the write.</param>
        protected override async Task WriteBulkAsync(BulkWrite write, CancellationToken cancellationToken)
        {
            var sqlConnection = write.Connection as SqlConnection ?? throw new DatabaseException($"SqlConnection required. '{write.Connection.GetType().Name}' received.");

            if (!write.Rows.HasRows)
                return;

            //Outside any transaction the copy has one of its own, so that a copy that fails or is
            //cancelled writes nothing: it would keep the rows it had sent.
            //A connection opened for this call is in no transaction unless one is ambient, which needs no
            //question to the server.
            var isOutsideOfAny = write.OpenedForThisCall && System.Transactions.Transaction.Current is null;
            var options = write.Transaction is null && (isOutsideOfAny || !await IsInATransaction(sqlConnection, cancellationToken))
                ? SqlBulkCopyOptions.UseInternalTransaction
                : SqlBulkCopyOptions.Default;
            using var bulkCopy = new SqlBulkCopy(sqlConnection, options, write.Transaction as SqlTransaction);

            bulkCopy.DestinationTableName = write.Table.NameFormatted;

            foreach (var column in write.Columns)
                bulkCopy.ColumnMappings.Add(column.Name, column.Name);

            bulkCopy.BulkCopyTimeout = write.TimeoutSeconds;
            await bulkCopy.WriteToServerAsync(write.Rows, cancellationToken);
        }

        //A transaction no SqlTransaction was passed for, ambient or enlisted by hand: only the
        //server knows of both. A copy with a transaction of its own would nest in it, and its
        //rollback would roll back both, leaving what the caller writes next outside the transaction.
        private static async Task<bool> IsInATransaction(SqlConnection connection, CancellationToken cancellationToken)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT @@TRANCOUNT";
            return (int)(await command.ExecuteScalarAsync(cancellationToken))! > 0;
        }

        //The calls of an upsert lock ranges of the index of the match, and can end each other on one
        //that is not the primary key.
        internal override RunAgain RunAgainAfter(DbException error)
            => error is SqlException { Number: 1205 } ? RunAgain.Again : base.RunAgainAfter(error);

        /// <summary>
        ///     One batch: <c>UPDATE</c> under <c>UPDLOCK, SERIALIZABLE</c>, which holds the row or the
        ///     place where it would be, then <c>INSERT</c> when nothing was updated. A call made in no
        ///     transaction opens one, with <c>XACT_ABORT</c> so that a failure or a cancellation leaves
        ///     nothing behind. For another match than the key, more than one matching row is refused
        ///     before anything is written, and the key of the row is selected.
        /// </summary>
        public override TextStatement GetUpsertStatement(UpsertDescriptor upsert)
        {
            ArgumentNullException.ThrowIfNull(upsert);

            var table = upsert.Table.NameFormatted;
            var where = GetMatchClause(upsert);

            //One statement that writes: it needs no transaction of its own.
            if (upsert.MatchesKey && upsert.Update.Count == 0)
                return new TextStatement { TableDescriptor = upsert.Table, Text = GetInsertWhereNoneText(upsert, where) + ";" };

            var text = new StringBuilder("DECLARE @cl2j_own bit = CASE WHEN @@TRANCOUNT = 0 THEN 1 ELSE 0 END;\n")
                .Append("IF @cl2j_own = 1 BEGIN SET XACT_ABORT ON; BEGIN TRANSACTION; END;\n");

            if (!upsert.MatchesKey)
            {
                var message = $"More than one row of {table} matches: the match of an upsert names one row.".Replace("'", "''", StringComparison.Ordinal);
                text.Append($"IF (SELECT COUNT(*) FROM (SELECT TOP (2) 1 AS [x] FROM {table} WITH (UPDLOCK, SERIALIZABLE) WHERE {where}) AS [m]) > 1")
                    .Append($" THROW 50000, N'{message}', 1;\n");
            }

            if (upsert.Update.Count > 0)
            {
                var set = string.Join(", ", upsert.Update.Select(c => $"{c.NameFormatted}={FormatParameterName(c.ParameterName)}"));
                text.Append($"UPDATE {table} WITH (UPDLOCK, SERIALIZABLE) SET {set} WHERE {where};\n")
                    .Append($"IF @@ROWCOUNT = 0 INSERT INTO {table} ({GetInsertColumns(upsert)}) VALUES ({GetInsertValues(upsert)});\n");
            }
            else
                text.Append(GetInsertWhereNoneText(upsert, where)).Append(";\n");

            if (!upsert.MatchesKey && upsert.Table.Keys.Count > 0)
                text.Append($"SELECT {string.Join(',', upsert.Table.Keys.Select(k => k.NameFormatted))} FROM {table} WHERE {where};\n");

            text.Append("IF @cl2j_own = 1 COMMIT;");

            return new TextStatement { TableDescriptor = upsert.Table, Text = text.ToString() };
        }

        /// <summary>
        ///     <c>INSERT ... SELECT ... WHERE NOT EXISTS</c>, the search under
        ///     <c>UPDLOCK, SERIALIZABLE</c>: one statement, so that it needs no transaction.
        /// </summary>
        public override TextStatement GetInsertIfNotExistsStatement(UpsertDescriptor upsert)
        {
            ArgumentNullException.ThrowIfNull(upsert);

            var identity = upsert.Table.Keys.FirstOrDefault(k => k.KeySource == KeySource.Server && HasIdentityReadBack(k));
            var answer = identity is null ? "SELECT 1" : GetIdentityRetrieval(upsert.Table, identity).TrimStart(';');

            return new TextStatement
            {
                TableDescriptor = upsert.Table,
                Text = $"{GetInsertWhereNoneText(upsert, GetMatchClause(upsert))};\nIF @@ROWCOUNT = 1 {answer};"
            };
        }

        //The value parameter, typed as it is stored, decides the row. A second one stands beside it:
        //for another match than the key, typed as a filter, so that the index is sought; for a string
        //key, whose value parameter holds only what the code page does, typed to compare it whole.
        private string GetMatchClause(UpsertDescriptor upsert)
            => string.Join(" AND ", upsert.Match.Select(c =>
            {
                var value = $"{c.NameFormatted}={FormatParameterName(c.ParameterName)}";
                return upsert.MatchesKey && !ParameterTyping.LosesCharacters(c)
                    ? value
                    : $"{c.NameFormatted}={FormatParameterName(UpsertDescriptor.SearchParameterName(c))} AND {value}";
            }));

        private static string GetInsertColumns(UpsertDescriptor upsert)
            => string.Join(',', upsert.Insert.Select(c => c.NameFormatted));

        private string GetInsertValues(UpsertDescriptor upsert)
            => string.Join(',', upsert.Insert.Select(c => FormatParameterName(c.ParameterName)));

        private string GetInsertWhereNoneText(UpsertDescriptor upsert, string where)
            => $"INSERT INTO {upsert.Table.NameFormatted} ({GetInsertColumns(upsert)}) SELECT {GetInsertValues(upsert)}"
                + $" WHERE NOT EXISTS (SELECT 1 FROM {upsert.Table.NameFormatted} WITH (UPDLOCK, SERIALIZABLE) WHERE {where})";

        /// <inheritdoc />
        protected override string QuoteIdentifier(string name)
        {
            //As QUOTENAME does: a closing bracket is the only character that can end the identifier.
            return "[" + name.Replace("]", "]]", StringComparison.Ordinal) + "]";
        }

        /// <inheritdoc />
        protected override string GetJsonColumnType(ColumnAttribute attribute)
        {
            var length = attribute.Length <= 0 ? "max" : attribute.Length.ToString();
            //nvarchar, not varchar: JSON is Unicode text, and a varchar column replaces every character
            //outside its collation by ? without an error.
            return $"nvarchar({length})";
        }

        //FormatDecimal takes an attribute, its 6.7 signature: it is given the precision and scale
        //the column carries, not the ones on the property.
        private static ColumnAttribute DecimalSettings(ColumnDescriptor column)
            => new() { Length = column.Length, Decimals = column.Decimals };

        /// <inheritdoc />
        protected override string? MapClrType(Type type, ColumnDescriptor column)
        {
            if (type.IsEnum)
                return "int";
            if (type == typeof(bool))
                return "bit";
            if (type == typeof(byte))
                return "tinyint";
            if (type == typeof(short))
                return "smallint";
            if (type == typeof(int))
                return "int";
            //long used to share the int branch, so anything past int.MaxValue overflowed the
            //column this library had created for it.
            if (type == typeof(long))
                return "bigint";
            //double and float used to share the decimal branch. With no Length that landed on
            //bare decimal, which SQL Server reads as decimal(18,0) — so 1.5 was stored as 2.
            //These are floating-point values and the server has floating-point types for them.
            if (type == typeof(double))
                return "float";
            if (type == typeof(float))
                return "real";
            if (type == typeof(decimal))
                return FormatDecimal(DecimalSettings(column));
            //GetColumnKeyType always knew about Guid; this did not, so a Guid that was not a
            //key fell through to the default and was stored as text.
            if (type == typeof(Guid))
                return "uniqueidentifier";
            if (type == typeof(string))
                return column.Length > 0 ? $"varchar({column.Length})" : "varchar(max)";
            if (type == typeof(byte[]))
                return column.Length > 0 ? $"varbinary({column.Length})" : "varbinary(max)";
            if (type == typeof(DateTimeOffset))
                return "datetimeoffset";
            if (type == typeof(DateTime))
                return "datetime2";
            if (type == typeof(DateOnly))
                return "date";
            if (type == typeof(TimeOnly) || type == typeof(TimeSpan))
                return "time";
            if (type == typeof(char))
                return "char(1)";

            return null;
        }

        /// <inheritdoc />
        protected override string IdentityKeyDeclaration => " IDENTITY(1,1) PRIMARY KEY";

        /// <inheritdoc />
        protected override string GuidKeyDeclaration => " DEFAULT NEWID() PRIMARY KEY";
    }
}
