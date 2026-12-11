using System.Data;
using System.Data.Common;
using System.Globalization;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Descriptors;
using cl2j.Database.Exceptions;
using cl2j.Database.Helpers;
using Microsoft.Data.SqlClient;

namespace cl2j.Database.SqlServer
{
    internal sealed class SqlServerCommandBuilder(IIdentifierGenerator? identifierGenerator) : RelationalCommandBuilder(identifierGenerator)
    {
        public override bool Support(DbConnection connection)
        {
            return connection is SqlConnection;
        }

        //The server compares parameter names by its collation, which takes more for one than case:
        //a width, a kana, a character that weighs nothing. Not everything a collation folds is here
        //(ß and ss stay apart): a database that folds names so refuses two columns named that way.
        private static readonly StringComparer ParameterNames = StringComparer.Create(CultureInfo.InvariantCulture,
            CompareOptions.IgnoreCase | CompareOptions.IgnoreKanaType | CompareOptions.IgnoreWidth);

        protected override bool IsParameterName(string name) => SqlServerParameterNames.IsValid(name);

        protected override StringComparer ParameterNameComparer => ParameterNames;

        //dbo is what SQL Server puts a table in when the type names no schema.
        protected override string? DefaultSchemaName => "dbo";

        protected override string GetIdentityRetrieval(TableDescriptor table, ColumnDescriptor identity)
        {
            //SCOPE_IDENTITY returns numeric(38,0); cast it back to the type the caller declared
            //so ExecuteScalar hands over an int rather than a decimal.
            var cast = identity.StoredType == Types.TypeLong ? "bigint" : "int";
            return $";SELECT CAST(SCOPE_IDENTITY() AS {cast})";
        }

        protected override async Task WriteBulkAsync(DbConnection connection, TableDescriptor table, IReadOnlyList<ColumnDescriptor> columns, DataTable rows, CancellationToken cancellationToken, DbTransaction? transaction)
        {
            var sqlConnection = connection as SqlConnection ?? throw new DatabaseException($"SqlConnection required. '{connection.GetType().Name}' received.");

            using var bulkCopy = new SqlBulkCopy(sqlConnection, SqlBulkCopyOptions.Default, transaction as SqlTransaction);

            bulkCopy.DestinationTableName = table.NameFormatted;

            foreach (var column in rows.Columns)
                bulkCopy.ColumnMappings.Add(column.ToString(), column.ToString());

            bulkCopy.BulkCopyTimeout = connection.GetDatabaseOptions().GetBulkInsertTimeoutSeconds(connection.ConnectionTimeout);
            await bulkCopy.WriteToServerAsync(rows, cancellationToken);
        }

        protected override string QuoteIdentifier(string name)
        {
            //As QUOTENAME does: a closing bracket is the only character that can end the identifier.
            return "[" + name.Replace("]", "]]", StringComparison.Ordinal) + "]";
        }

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

        protected override string? MapClrType(Type type, ColumnDescriptor column)
        {
            if (type.IsEnum)
                return "int";
            if (type == Types.TypeBool)
                return "bit";
            if (type == Types.TypeByte)
                return "tinyint";
            if (type == Types.TypeShort)
                return "smallint";
            if (type == Types.TypeInt)
                return "int";
            //long used to share the int branch, so anything past int.MaxValue overflowed the
            //column this library had created for it.
            if (type == Types.TypeLong)
                return "bigint";
            //double and float used to share the decimal branch. With no Length that landed on
            //bare decimal, which SQL Server reads as decimal(18,0) — so 1.5 was stored as 2.
            //These are floating-point values and the server has floating-point types for them.
            if (type == Types.TypeDouble)
                return "float";
            if (type == Types.TypeFloat)
                return "real";
            if (type == Types.TypeDecimal)
                return FormatDecimal(DecimalSettings(column));
            //GetColumnKeyType always knew about Guid; this did not, so a Guid that was not a
            //key fell through to the default and was stored as text.
            if (type == Types.TypeGuid)
                return "uniqueidentifier";
            if (type == Types.TypeString)
                return column.Length > 0 ? $"varchar({column.Length})" : "varchar(max)";
            if (type == Types.TypeByteArray)
                return column.Length > 0 ? $"varbinary({column.Length})" : "varbinary(max)";
            if (type == Types.TypeDateTimeOffset)
                return "datetimeoffset";
            if (type == Types.TypeDateTime)
                return "datetime2";
            if (type == Types.TypeDateOnly)
                return "date";
            if (type == Types.TypeTimeOnly || type == Types.TypeTimeSpan)
                return "time";
            if (type == Types.TypeChar)
                return "char(1)";

            return null;
        }

        protected override string IdentityKeyDeclaration => " IDENTITY(1,1) PRIMARY KEY";

        protected override string GuidKeyDeclaration => " DEFAULT NEWID() PRIMARY KEY";
    }
}
