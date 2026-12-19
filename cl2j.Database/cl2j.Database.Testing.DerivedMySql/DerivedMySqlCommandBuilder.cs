using cl2j.Database.CommandBuilders;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Descriptors;
using cl2j.Database.MySql;

namespace cl2j.Database.Testing.DerivedMySql
{
    /// <summary>
    ///     A provider for an engine of the MySQL family: the MySQL builder, with what differs. It
    ///     serves a <c>MySqlConnection</c> and is registered with
    ///     <c>services.AddMySqlDatabase&lt;DerivedMySqlCommandBuilder&gt;(...)</c>.
    /// </summary>
    public class DerivedMySqlCommandBuilder : MySqlCommandBuilder
    {
        /// <summary>A builder of the MySQL family.</summary>
        public DerivedMySqlCommandBuilder()
        {
        }

        /// <summary>
        ///     Names the storage engine. A server of this family can be set up with a default that has
        ///     no transactions (MyISAM, Aria), where a rollback leaves the rows in place, and the
        ///     library counts on it: a bulk insert writes all of its rows or none.
        /// </summary>
        public override TextStatement GetCreateTableStatement(TableDescriptor table)
        {
            var statement = base.GetCreateTableStatement(table);
            statement.Text += " ENGINE=InnoDB";
            return statement;
        }

        /// <summary>
        ///     The column MariaDB makes of <c>json</c>, for a JSON property without a length. It has
        ///     no JSON type of its own: <c>json</c> is its alias of
        ///     <c>longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_bin</c>.
        ///
        ///     <para>
        ///     The character set and the collation are written out: a bare <c>longtext</c> takes
        ///     those of the table, whose collation usually ignores case. MariaDB (10.4.3 and later)
        ///     also checks the column with <c>json_valid</c>. That check is not reproduced here: the
        ///     library writes <c>DEFAULT</c> and <c>NOT NULL</c> after this text, and a constraint
        ///     cannot come before them. A value written by other means is not validated.
        ///     </para>
        /// </summary>
        protected override string GetJsonColumnType(ColumnAttribute attribute)
            => attribute.Length <= 0 ? "longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_bin" : base.GetJsonColumnType(attribute);

        /// <summary>
        ///     A <c>short</c> key is also numbered by the server: this family auto-increments any
        ///     integer type, so a small lookup table can keep a two-byte key without the application
        ///     choosing its values.
        /// </summary>
        protected override bool IsServerSuppliedType(Type storedType)
            => storedType == typeof(short) || base.IsServerSuppliedType(storedType);
    }
}
