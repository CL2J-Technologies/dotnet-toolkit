using System.Data;
using System.Data.Common;
using System.Globalization;
using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Descriptors;
using cl2j.Database.Exceptions;
using cl2j.Database.Keys;
using Npgsql;
using NpgsqlTypes;

namespace cl2j.Database.PostgreSql
{
    /// <summary>
    ///     The PostgreSQL provider, on <c>Npgsql</c>. Requires PostgreSQL 13 or later: a Guid key is
    ///     declared <c>DEFAULT gen_random_uuid()</c>, which is built in from 13 (it needed the
    ///     pgcrypto extension before).
    ///
    ///     <para>
    ///     Every statement comes from <see cref="RelationalCommandBuilder"/>. What is PostgreSQL's
    ///     own: quoting, the type map, the identity retrieval (<c>RETURNING</c>), the three
    ///     parameter adjustments Npgsql needs (<see cref="PrepareParameter"/>) and the bulk load
    ///     (binary <c>COPY</c>).
    ///     </para>
    ///
    ///     <para>
    ///     Derive from it to serve a related engine: override what differs and register the class with
    ///     <c>services.AddPostgreSqlDatabase&lt;TBuilder&gt;(...)</c>.
    ///     </para>
    /// </summary>
    public class PostgreSqlCommandBuilder : RelationalCommandBuilder
    {
        internal override bool RefusesStatementsInAFailedTransaction => true;

        /// <inheritdoc />
        public override bool Support(DbConnection connection)
        {
            return connection is NpgsqlConnection;
        }

        /// <summary>
        ///     The text of <c>GetQueryStatement</c> with <c>LIMIT 1</c>, so that the server sends one row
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
                Text = statement.Text + " LIMIT 1"
            };
            foreach (var parameter in statement.Parameters)
                single.Parameters.Add(parameter);

            return single;
        }

        //What Npgsql reads after the @. It compares parameter names without case, which the base
        //does too.
        /// <inheritdoc />
        protected override bool IsParameterName(string name)
            => name.Length > 0 && name.All(c => char.IsLetterOrDigit(c) || c is '_' or '.');

        //A table whose type names no schema lives in the first schema of the search path, which
        //current_schema() reports.
        /// <inheritdoc />
        protected override string CurrentSchemaExpression => "current_schema()";

        /// <summary>
        ///     <c>INSERT ... ON CONFLICT (match) DO UPDATE</c>: the match needs a unique index. For
        ///     another match than the key, <c>RETURNING</c> gives the key of the row.
        /// </summary>
        public override TextStatement GetUpsertStatement(UpsertDescriptor upsert)
        {
            ArgumentNullException.ThrowIfNull(upsert);

            var readKey = !upsert.MatchesKey && upsert.Table.Keys.Count > 0;
            var set = string.Join(", ", upsert.Update.Select(c => $"{c.NameFormatted}=EXCLUDED.{c.NameFormatted}"));

            //DO NOTHING answers no row. To read the key, the row is assigned its own value: that of
            //the call may differ from it where the column compares them as equal.
            if (set.Length == 0 && readKey)
                set = $"{upsert.Match[0].NameFormatted}={QuoteIdentifier(upsert.Table.Name)}.{upsert.Match[0].NameFormatted}";

            var text = GetInsertOnConflictText(upsert) + (set.Length == 0 ? " DO NOTHING" : " DO UPDATE SET " + set);
            if (readKey)
                text += " RETURNING " + string.Join(',', upsert.Table.Keys.Select(k => k.NameFormatted));

            return new TextStatement { TableDescriptor = upsert.Table, Text = text };
        }

        /// <summary>
        ///     <c>INSERT ... ON CONFLICT (match) DO NOTHING RETURNING</c>, which answers a row only
        ///     for one that was added.
        /// </summary>
        public override TextStatement GetInsertIfNotExistsStatement(UpsertDescriptor upsert)
        {
            ArgumentNullException.ThrowIfNull(upsert);

            var identity = upsert.Table.Keys.FirstOrDefault(k => k.KeySource == KeySource.Server && HasIdentityReadBack(k));
            var answer = identity is null ? " RETURNING 1" : GetIdentityRetrieval(upsert.Table, identity);

            return new TextStatement { TableDescriptor = upsert.Table, Text = GetInsertOnConflictText(upsert) + " DO NOTHING" + answer };
        }

        private string GetInsertOnConflictText(UpsertDescriptor upsert)
            => $"INSERT INTO {upsert.Table.NameFormatted} ({string.Join(',', upsert.Insert.Select(c => c.NameFormatted))})"
                + $" VALUES ({string.Join(',', upsert.Insert.Select(c => FormatParameterName(c.ParameterName)))})"
                + $" ON CONFLICT ({string.Join(',', upsert.Match.Select(c => c.NameFormatted))})";

        /// <summary>
        ///     A double quote inside a name is doubled. Quoting also stops PostgreSQL folding the
        ///     name to lower case, so what the type declares is what the catalog holds, and
        ///     "RoundTrip" and roundtrip are two different tables.
        /// </summary>
        protected override string QuoteIdentifier(string name)
        {
            return "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        }

        /// <summary>
        ///     The column keeps the type it was declared with (<c>integer</c> or <c>bigint</c>), so
        ///     <c>Insert&lt;TIn, int&gt;</c> and <c>Insert&lt;TIn, long&gt;</c> get exactly that
        ///     type back.
        /// </summary>
        /// <param name="table">The table inserted into.</param>
        /// <param name="identity">The key to read back.</param>
        protected override string GetIdentityRetrieval(TableDescriptor table, ColumnDescriptor identity)
        {
            return $" RETURNING {identity.NameFormatted}";
        }

        /// <summary>
        ///     <c>GENERATED BY DEFAULT</c> rather than <c>ALWAYS</c>: the latter refuses an explicit
        ///     value, and a caller may well want to seed a row.
        /// </summary>
        protected override string IdentityKeyDeclaration => " GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY";

        /// <inheritdoc />
        protected override string GuidKeyDeclaration => " DEFAULT gen_random_uuid() PRIMARY KEY";

        /// <inheritdoc />
        protected override string GetJsonColumnType(ColumnAttribute attribute)
        {
            return attribute.Length <= 0 ? "jsonb" : $"varchar({attribute.Length})";
        }

        //FormatDecimal takes an attribute, its 6.7 signature: it is given the precision and scale
        //the column carries, not the ones on the property.
        private static ColumnAttribute DecimalSettings(ColumnDescriptor column)
            => new() { Length = column.Length, Decimals = column.Decimals };

        /// <summary>
        ///     The SQL Server mapping, translated. The differences that matter to a caller:
        ///     <list type="bullet">
        ///         <item><c>string</c> without a length is <c>text</c>, stored exactly like
        ///         <c>varchar</c>. With a length it is <c>varchar(n)</c>, counted in characters.</item>
        ///         <item><c>DateTimeOffset</c> is <c>timestamptz</c>: the instant is kept, the offset
        ///         is not, and Npgsql refuses to write an offset other than zero.</item>
        ///         <item><c>DateTime</c> is <c>timestamp</c> (no time zone), like SQL Server's
        ///         <c>datetime2</c>: no kind is stored.</item>
        ///         <item><c>byte</c> is <c>smallint</c>: PostgreSQL has no one-byte integer.</item>
        ///         <item><c>TimeSpan</c> is <c>interval</c>, a duration: it is not limited to a day.</item>
        ///         <item>Temporal types carry six fractional digits; .NET has seven.</item>
        ///     </list>
        /// </summary>
        protected override string? MapClrType(Type type, ColumnDescriptor column)
        {
            if (type.IsEnum)
                return "integer";
            if (type == typeof(bool))
                return "boolean";
            if (type == typeof(byte) || type == typeof(short))
                return "smallint";
            if (type == typeof(int))
                return "integer";
            if (type == typeof(long))
                return "bigint";
            if (type == typeof(double))
                return "double precision";
            if (type == typeof(float))
                return "real";
            if (type == typeof(decimal))
                return FormatDecimal(DecimalSettings(column), "numeric");
            if (type == typeof(Guid))
                return "uuid";
            if (type == typeof(string))
                return column.Length > 0 ? $"varchar({column.Length})" : "text";
            if (type == typeof(byte[]))
                return "bytea";
            if (type == typeof(DateTimeOffset))
                return "timestamptz";
            if (type == typeof(DateTime))
                return "timestamp";
            if (type == typeof(DateOnly))
                return "date";
            if (type == typeof(TimeOnly))
                return "time";
            if (type == typeof(TimeSpan))
                return "interval";
            if (type == typeof(char))
                return "char(1)";

            return null;
        }

        /// <summary>
        ///     Three adjustments, each for a value Npgsql would otherwise refuse or misplace:
        ///     <list type="bullet">
        ///         <item>a <see cref="DateTimeOffset"/> becomes UTC: <c>timestamptz</c> takes no other offset;</item>
        ///         <item>a <see cref="DateTime"/> becomes <see cref="DateTimeKind.Unspecified"/>: the core binds
        ///         it as <see cref="DbType.DateTime2"/>, i.e. <c>timestamp</c>, which refuses a Utc one;</item>
        ///         <item>a JSON column's string is typed <c>jsonb</c>, so the server does not see text where it expects
        ///         <c>jsonb</c> and no cast is written into the SQL.</item>
        ///     </list>
        ///     None of them changes the value: the instant, the ticks and the document stay as they were.
        /// </summary>
        public override void PrepareParameter(DbParameter parameter, ColumnDescriptor? column)
        {
            switch (parameter.Value)
            {
                case DateTimeOffset moment:
                    parameter.Value = moment.ToUniversalTime();
                    break;
                case DateTime stamp when stamp.Kind != DateTimeKind.Unspecified:
                    parameter.Value = DateTime.SpecifyKind(stamp, DateTimeKind.Unspecified);
                    break;
            }

            if (parameter is NpgsqlParameter npgsql && column is not null && JsonType(column) is { } json)
                npgsql.NpgsqlDbType = json;
        }

        /// <summary>
        ///     The Npgsql type of a JSON column, or <c>null</c> when it is not one the library can
        ///     type: <c>jsonb</c> when it declares nothing, as declared when it says <c>json</c> or
        ///     <c>jsonb</c>, and none for a <c>Length</c> (a <c>varchar</c>, bound as text).
        /// </summary>
        private static NpgsqlDbType? JsonType(ColumnDescriptor column)
        {
            if (!column.Json)
                return null;

            if (string.IsNullOrWhiteSpace(column.TypeName))
                return column.Length <= 0 ? NpgsqlDbType.Jsonb : null;

            var typeName = column.TypeName.TrimStart();
            if (typeName.StartsWith("jsonb", StringComparison.OrdinalIgnoreCase))
                return NpgsqlDbType.Jsonb;
            if (typeName.StartsWith("json", StringComparison.OrdinalIgnoreCase))
                return NpgsqlDbType.Json;

            return null;
        }

        /// <summary>
        ///     Binary <c>COPY</c> (<see cref="NpgsqlConnection.BeginBinaryImportAsync(string, CancellationToken)"/>),
        ///     the equivalent of <c>SqlBulkCopy</c>.
        ///
        ///     <para>
        ///     <b>All or nothing.</b> A COPY is one statement: a duplicate key, a value the column
        ///     refuses, a cancellation or a dropped connection leaves no row behind. The importer is
        ///     completed only after the last row, and disposing it before that cancels the COPY. An
        ///     empty input writes nothing and does not touch the server. Inside a transaction the
        ///     rows commit and roll back with it.
        ///     </para>
        ///
        ///     <para>
        ///     Binary COPY is strict: each value must be written with the type of its column, or the
        ///     server refuses the stream. The type is therefore chosen per column from the stored
        ///     type, mirroring <see cref="MapClrType"/>. Npgsql has no per-importer transaction: the
        ///     COPY runs in the connection's current one, which is why the transaction given must be
        ///     the connection's own.
        ///     </para>
        /// </summary>
        /// <param name="write">The connection, the table, the columns, the rows and the timeout.</param>
        /// <param name="cancellationToken">Cancellation of the write.</param>
        protected override async Task WriteBulkAsync(BulkWrite write, CancellationToken cancellationToken)
        {
            var npgsqlConnection = write.Connection as NpgsqlConnection ?? throw new DatabaseException($"NpgsqlConnection required. '{write.Connection.GetType().Name}' received.");

            if (write.Transaction is not null && !ReferenceEquals(write.Transaction.Connection, write.Connection))
                throw new DatabaseException("The transaction does not belong to the connection.");

            var rows = write.Rows;
            if (!rows.HasRows)
                return;

            //Columns are matched by name, not by position.
            var columns = write.Columns;
            var ordinals = columns.Select(c => rows.GetOrdinal(c.Name)).ToArray();

            //Checked before the COPY starts: Npgsql breaks the connection when a token is cancelled
            //in the middle of the protocol exchange, and a token that is already cancelled should
            //leave the connection as it found it.
            cancellationToken.ThrowIfCancellationRequested();

            var copy = $"COPY {write.Table.NameFormatted} ({string.Join(',', columns.Select(c => c.NameFormatted))}) FROM STDIN (FORMAT BINARY)";

            var typeNames = columns.Select(WrittenTypeName).ToArray();

            await using var writer = await npgsqlConnection.BeginBinaryImportAsync(copy, cancellationToken);
            writer.Timeout = TimeSpan.FromSeconds(write.TimeoutSeconds);

            //ReadAsync looks at the token before each row.
            while (await rows.ReadAsync(cancellationToken))
            {
                await writer.StartRowAsync(cancellationToken);
                for (var c = 0; c < columns.Count; c++)
                {
                    var value = rows.GetValue(ordinals[c]);
                    if (value is DBNull)
                        await writer.WriteNullAsync(cancellationToken);
                    else
                        await WriteValue(writer, columns[c], typeNames[c], value, cancellationToken);
                }
            }

            await writer.CompleteAsync(cancellationToken);
        }

        //The name a column is written under when its declared type decides it: a handled column that
        //names its type, and a column whose type mapper names it. The stored type does not say it
        //then, and COPY refuses a value written as anything else. Worked out once per column.
        private static string? WrittenTypeName(ColumnDescriptor column)
            => column.DeclaredType is { Length: > 0 } declared && (column.TypeHandler is not null || string.IsNullOrEmpty(column.TypeName))
                ? DataTypeName(declared)
                : null;

        private static async Task WriteValue(NpgsqlBinaryImporter writer, ColumnDescriptor column, string? typeName, object value, CancellationToken cancellationToken)
        {
            //The stored type: the rows already hold what a handler turned the values into.
            var type = Nullable.GetUnderlyingType(column.StoredType) ?? column.StoredType;

            if (JsonType(column) is { } jsonType)
                await writer.WriteAsync((string)value, jsonType, cancellationToken);
            else if (column.Json)
                await writer.WriteAsync((string)value, NpgsqlDbType.Varchar, cancellationToken);
            else if (typeName is not null)
                await writer.WriteAsync(Normalize(value is Enum ? Convert.ToInt32(value, CultureInfo.InvariantCulture) : value), typeName, cancellationToken);
            //A declared type name leaves the choice to Npgsql, with the two corrections below.
            else if (!string.IsNullOrEmpty(column.TypeName))
                await writer.WriteAsync(Normalize(value), cancellationToken);
            else if (type.IsEnum)
                await writer.WriteAsync(Convert.ToInt32(value, CultureInfo.InvariantCulture), NpgsqlDbType.Integer, cancellationToken);
            else if (type == typeof(bool))
                await writer.WriteAsync((bool)value, NpgsqlDbType.Boolean, cancellationToken);
            else if (type == typeof(byte))
                await writer.WriteAsync((short)(byte)value, NpgsqlDbType.Smallint, cancellationToken);
            else if (type == typeof(short))
                await writer.WriteAsync((short)value, NpgsqlDbType.Smallint, cancellationToken);
            else if (type == typeof(int))
                await writer.WriteAsync((int)value, NpgsqlDbType.Integer, cancellationToken);
            else if (type == typeof(long))
                await writer.WriteAsync((long)value, NpgsqlDbType.Bigint, cancellationToken);
            else if (type == typeof(double))
                await writer.WriteAsync((double)value, NpgsqlDbType.Double, cancellationToken);
            else if (type == typeof(float))
                await writer.WriteAsync((float)value, NpgsqlDbType.Real, cancellationToken);
            else if (type == typeof(decimal))
                await writer.WriteAsync((decimal)value, NpgsqlDbType.Numeric, cancellationToken);
            else if (type == typeof(Guid))
                await writer.WriteAsync((Guid)value, NpgsqlDbType.Uuid, cancellationToken);
            else if (type == typeof(string))
                await writer.WriteAsync((string)value, NpgsqlDbType.Varchar, cancellationToken);
            else if (type == typeof(char))
                await writer.WriteAsync(((char)value).ToString(), NpgsqlDbType.Char, cancellationToken);
            else if (type == typeof(byte[]))
                await writer.WriteAsync((byte[])value, NpgsqlDbType.Bytea, cancellationToken);
            else if (type == typeof(DateTimeOffset))
                await writer.WriteAsync(((DateTimeOffset)value).UtcDateTime, NpgsqlDbType.TimestampTz, cancellationToken);
            else if (type == typeof(DateTime))
                //Whatever its kind: with the type named, Npgsql writes the ticks as they are.
                await writer.WriteAsync((DateTime)value, NpgsqlDbType.Timestamp, cancellationToken);
            else if (type == typeof(DateOnly))
                await writer.WriteAsync((DateOnly)value, NpgsqlDbType.Date, cancellationToken);
            else if (type == typeof(TimeOnly))
                await writer.WriteAsync((TimeOnly)value, NpgsqlDbType.Time, cancellationToken);
            else if (type == typeof(TimeSpan))
                await writer.WriteAsync((TimeSpan)value, NpgsqlDbType.Interval, cancellationToken);
            else
                await writer.WriteAsync(value, cancellationToken);
        }

        //The name Npgsql looks a declared column type up by: without length or precision, and in the
        //lower case the server folds an unquoted name to.
        private static string DataTypeName(string declared)
        {
            var open = declared.IndexOf('(', StringComparison.Ordinal);
            var close = declared.IndexOf(')', StringComparison.Ordinal);
            if (open >= 0 && close > open)
                declared = declared.Remove(open, close - open + 1);

            declared = declared.Trim();
            if (!declared.Contains('"', StringComparison.Ordinal))
                declared = declared.ToLowerInvariant();

            //SQL's char is character; unquoted, Npgsql takes "char" for the internal one-byte type.
            return declared == "char" ? "character" : declared;
        }

        //A value written without a type: a DateTimeOffset has to be UTC for Npgsql. (A DateTime of
        //any kind is written as it is; unlike a parameter, COPY does not refuse a Utc one.)
        private static object Normalize(object value) => value is DateTimeOffset moment ? moment.UtcDateTime : value;
    }
}
