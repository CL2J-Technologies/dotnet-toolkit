using System.Data.Common;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;

namespace cl2j.Database.CommandBuilders
{
    public interface ICommandBuilder
    {
        bool Support(DbConnection connection);

        IDatabaseFormatter DatabaseFormatter { get; }

        //The statements are those of one table, given as its descriptor: the default table of a type
        //is the one TableDescriptorFactory describes for the formatter of the builder, any other
        //table is a moved copy of it, which only a RelationalCommandBuilder is asked for.

        /// <summary>The statement that tells whether <paramref name="table"/> exists.</summary>
        TextStatement GetTableExistsStatement(TableDescriptor table);

        /// <summary>The statement that drops <paramref name="table"/>.</summary>
        TextStatement GetDropTableStatement(TableDescriptor table);

        /// <summary>The statement that creates <paramref name="table"/>.</summary>
        TextStatement GetCreateTableStatement(TableDescriptor table);

        /// <summary>The <c>INSERT</c> into <paramref name="table"/>.</summary>
        TextStatement GetInsertStatement(TableDescriptor table);

        /// <summary>The <c>UPDATE</c> of every non-key column of <paramref name="table"/>, filtered by the keys.</summary>
        TextStatement GetUpdateStatement(TableDescriptor table);

        /// <summary>The <c>UPDATE</c> of one named non-key column of <paramref name="table"/>, filtered by the keys.</summary>
        TextStatement GetUpdateColumnStatement(TableDescriptor table, string columnName);

        /// <summary>The <c>DELETE</c> from <paramref name="table"/>, filtered by the keys.</summary>
        TextStatement GetDeleteStatement(TableDescriptor table);

        /// <summary>The <c>SELECT</c> of every column of <paramref name="table"/>, unfiltered.</summary>
        TextStatement GetQueryStatement(TableDescriptor table);

        /// <summary>The <c>SELECT</c> of <paramref name="table"/> filtered by one equality predicate per column of <paramref name="paramType"/>.</summary>
        TextStatement GetQueryStatement(TableDescriptor table, Type paramType);

        /// <summary>
        ///     The <c>SELECT</c> of <c>Exists(filter)</c> and <c>QuerySingle(filter)</c>, which read one
        ///     row: the text of <see cref="GetQueryStatement(TableDescriptor, Type)"/>, limited to one
        ///     row where the builder knows how. By default it is that text unchanged.
        /// </summary>
        TextStatement GetQuerySingleStatement(TableDescriptor table, Type paramType) => GetQueryStatement(table, paramType);
        /// <summary>
        ///     The statement of <c>Upsert</c>: updates the row that <paramref name="upsert"/> matches, or
        ///     inserts one when none does, so that several callers at once get neither an error nor two
        ///     rows. It answers no result when the match is the primary key
        ///     (<see cref="UpsertDescriptor.MatchesKey"/>), and otherwise one row: the key columns of the
        ///     table, by name, as stored (no result for a table without a key).
        ///     A match column is bound under its parameter name and, for another match than the key,
        ///     also under <see cref="UpsertDescriptor.SearchParameterName"/>.
        /// </summary>
        /// <exception cref="NotSupportedException">The builder writes no such statement, or not for this match.</exception>
        TextStatement GetUpsertStatement(UpsertDescriptor upsert)
            => throw new NotSupportedException($"'{GetType().Name}' does not support Upsert: it writes no statement for it.");

        /// <summary>
        ///     The statement of <c>InsertIfNotExists</c>: inserts the row unless one that
        ///     <paramref name="upsert"/> matches is already there. It answers one row when the row was
        ///     added and none otherwise; the first column of that row is the identity when the table has one
        ///     to read back, else <c>1</c>. Parameters are bound as for <see cref="GetUpsertStatement"/>.
        /// </summary>
        /// <exception cref="NotSupportedException">The builder writes no such statement, or not for this match.</exception>
        TextStatement GetInsertIfNotExistsStatement(UpsertDescriptor upsert)
            => throw new NotSupportedException($"'{GetType().Name}' does not support InsertIfNotExists: it writes no statement for it.");


        /// <summary>The <c>SELECT</c> of <paramref name="table"/> filtered by its key column(s).</summary>
        TextStatement GetQueryByKeyStatement(TableDescriptor table);

        /// <summary>The <c>SELECT</c> of <paramref name="table"/> filtered by <c>key IN (...)</c>, one parameter for each of <paramref name="values"/>.</summary>
        TextStatement GetQueryByKeysStatement(TableDescriptor table, IEnumerable<object> values);

        /// <summary>
        ///     Inserts the items on a connection the caller holds, in <paramref name="transaction"/>
        ///     when one is given.
        /// </summary>
        /// <param name="connection">The connection to write on.</param>
        /// <param name="items">The rows.</param>
        /// <param name="options">The options of the database the operation runs for, which give the bulk insert timeout.</param>
        /// <param name="cancellationToken">Cancellation of the write.</param>
        /// <param name="transaction">The transaction of <paramref name="connection"/> to write in.</param>
        Task BulkInsert<TIn>(DbConnection connection, IEnumerable<TIn> items, DatabaseOptions options, CancellationToken cancellationToken, DbTransaction? transaction = null);

        /// <summary>
        ///     The most keys a single query-by-keys statement may carry. A longer list is split
        ///     into several statements by the caller.
        ///
        ///     <para>
        ///     Each key is one bound parameter, so this is bounded by the server's parameter limit:
        ///     2100 on SQL Server, 65,535 on PostgreSQL. The default of 2000 fits under the smallest
        ///     of them; override it to go higher where the server allows. Must be greater than zero.
        ///     </para>
        /// </summary>
        int MaxKeysPerStatement => QueryKeyBatches.MaxKeysPerStatement;

        /// <summary>
        ///     Called for every parameter the library binds on a command, once the core has set its
        ///     name, value, <see cref="System.Data.DbType"/>, size and precision, and before the
        ///     command runs. Lets a provider adjust what its driver needs, for instance a
        ///     provider-specific type for a JSON column, or a conversion its driver insists on.
        ///
        ///     <para>
        ///     <paramref name="column"/> is the column the parameter stands for, or <c>null</c> when
        ///     there is none. It is not called by <c>BulkInsert</c>, which writes values itself.
        ///     The default does nothing.
        ///     </para>
        /// </summary>
        void PrepareParameter(DbParameter parameter, ColumnDescriptor? column) { }
    }
}
