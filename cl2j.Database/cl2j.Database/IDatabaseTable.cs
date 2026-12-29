using System.Linq.Expressions;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;

namespace cl2j.Database
{
    /// <summary>
    ///     The operations of the library on one table holding <typeparamref name="T"/>: the default
    ///     one, or another named at run time. Made by <c>Table&lt;T&gt;()</c> on an
    ///     <see cref="IDatabase"/> or an <see cref="IDatabaseSession"/>.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///     The operations apply the type handlers, key generation and identity write-back of their
    ///     database. Raw SQL is not offered: the library never rewrites it.
    ///     </para>
    ///     <para>
    ///     A view of a database opens a connection for each operation, closes it afterwards and logs a
    ///     failure as the database does. A view of a session runs on the session's connection, in its
    ///     transaction, with the configuration of its database; it checks the session before each
    ///     operation, never opens the connection, and logs a failure as the database does.
    ///     </para>
    ///     <para>
    ///     A view keeps the statements it builds. A view of a database may be used from several
    ///     threads, one of a session as far as the session may be. Making one costs little, but a view
    ///     that is kept builds each statement once.
    ///     </para>
    ///     <para>
    ///     A table other than the default one needs a command builder that derives from
    ///     <see cref="RelationalCommandBuilder"/>, as those of the provider packages do. One that does
    ///     not fails with a <see cref="Exceptions.DatabaseException"/>.
    ///     </para>
    ///     <para>
    ///     This is an interface so that code that takes a table can be tested without a database: a
    ///     fake <see cref="IDatabase"/> returns a fake of this from <c>Table&lt;T&gt;()</c>.
    ///     </para>
    /// </remarks>
    public interface IDatabaseTable<T>
    {
        #region DDL

        /// <summary>Whether the table is there, as the catalog of the server says.</summary>
        Task<bool> TableExists(CancellationToken cancellationToken = default);

        /// <summary>Creates the table from the description of <typeparamref name="T"/>.</summary>
        /// <remarks>
        ///     In a table other than the one the type declares, a <c>[ForeignKey]</c> constraint is given
        ///     a name made from its own and the table's: a server takes a constraint name once.
        /// </remarks>
        Task CreateTable(CancellationToken cancellationToken = default);

        /// <summary>Creates the table when it is not there.</summary>
        Task CreateTableIfRequired(CancellationToken cancellationToken = default);

        /// <summary>Drops the table. Fails when it is not there.</summary>
        Task DropTable(CancellationToken cancellationToken = default);

        /// <summary>Drops the table when it is there.</summary>
        Task DropTableIfExists(CancellationToken cancellationToken = default);

        #endregion

        #region Commands

        /// <summary>
        ///     A fresh string key for <typeparamref name="T"/>, from the key generator <c>Insert</c> uses
        ///     for a generated key, or the one a key the caller supplies names for this. The key
        ///     column is the first one the caller supplies that has a generator, else the first one
        ///     that has a generator.
        ///
        ///     <para>
        ///     Nothing is reserved. For a key the caller supplies this is how the caller gets the value
        ///     to set before <c>Insert</c>, which sends it as is. For a generated key <c>Insert</c> still
        ///     replaces the property with a key of its own, so the value is for use outside <c>Insert</c>
        ///     (raw SQL, correlation).
        ///     </para>
        /// </summary>
        /// <exception cref="Exceptions.DatabaseException">
        ///     <typeparamref name="T"/> has no key with a key generator (an identity, a Guid and a
        ///     caller-supplied key that names no generator have nothing to generate).
        /// </exception>
        /// <exception cref="InvalidOperationException">
        ///     The key generator makes keys of another type than <c>string</c>: use
        ///     <see cref="NewKey{TKey}(CancellationToken)"/>.
        /// </exception>
        Task<string> NewKey(CancellationToken cancellationToken = default);

        /// <summary>
        ///     A fresh value for the key of <typeparamref name="T"/> that has a key generator, from
        ///     that generator: the one <c>Insert</c> uses for a generated key, or the one a key the
        ///     caller supplies names for this. Nothing is reserved. <typeparamref name="TKey"/> is
        ///     the type the generator makes, or the type of the property when a type handler stores
        ///     the one as the other. On a view of a database the key is made in memory and no
        ///     connection is opened.
        /// </summary>
        /// <exception cref="InvalidOperationException">
        ///     No key of <typeparamref name="T"/> has a key generator, more than one has, or the key
        ///     is not a <typeparamref name="TKey"/>.
        /// </exception>
        Task<TKey> NewKey<TKey>(CancellationToken cancellationToken = default);

        /// <summary>
        ///     Inserts the item, setting each key a key generator supplies and writing the identity the
        ///     server picked back onto it. Returns that identity as the server gave it.
        /// </summary>
        Task<object?> Insert(T item, CancellationToken cancellationToken = default);

        /// <summary><see cref="Insert(T, CancellationToken)"/>, with what the server returned as a <typeparamref name="TOut"/>.</summary>
        Task<TOut?> Insert<TOut>(T item, CancellationToken cancellationToken = default);

        /// <summary>
        ///     Inserts the items with the provider's bulk path, setting each key a key generator supplies on every item.
        ///     No identity is read back.
        /// </summary>
        Task BulkInsert(IEnumerable<T> items, CancellationToken cancellationToken = default);

        /// <summary>
        ///     Updates the row with the primary key of the item, or inserts the item when there is none:
        ///     <see cref="Upsert(T, Expression{Func{T, object}}, Expression{Func{T, object}}, CancellationToken)"/>
        ///     with no match and nothing written by the insert only.
        /// </summary>
        /// <remarks>The token has no default: a call without one is a call of the other overload.</remarks>
        /// <exception cref="NotSupportedException">The implementation does not offer the operation.</exception>
        Task Upsert(T item, CancellationToken cancellationToken)
            => throw NotOffered(nameof(Upsert));

        /// <summary>
        ///     Updates the row the item matches, or inserts the item when there is none. An update writes
        ///     every column but the primary key, those of <paramref name="match"/> and those of
        ///     <paramref name="insertOnly"/>; when none is left, the row found is left as it is. Two calls
        ///     on the database at the same time on the same new row both succeed. In a transaction, and
        ///     on a session on SQL Server or MySQL, the server can end one with a deadlock.
        /// </summary>
        /// <param name="item">The row. A key it gets from a key generator is set on it.</param>
        /// <param name="match">
        ///     The properties that say which row is meant, <c>x =&gt; x.Email</c> or
        ///     <c>x =&gt; new { x.CallId, x.UserId }</c>: the primary key when <c>null</c>. Any other needs a
        ///     unique index, which the library does not create, and the key of the row written is then read
        ///     back into the item.
        /// </param>
        /// <param name="insertOnly">The properties an insert writes and an update leaves as they are.</param>
        /// <param name="cancellationToken">Cancels the operation.</param>
        /// <exception cref="ArgumentException">An expression does not name columns, or a match value is null.</exception>
        /// <exception cref="InvalidOperationException">No <paramref name="match"/>, and <typeparamref name="T"/> has no key.</exception>
        /// <exception cref="NotSupportedException">
        ///     The match holds a key the server supplies; the command builder has no such statement (MySQL
        ///     takes no match but the primary key); or the implementation does not offer the operation.
        /// </exception>
        /// <exception cref="Exceptions.DatabaseException">
        ///     MySQL: another unique index of the table already holds a value of the item. Elsewhere the
        ///     error of the server reaches the caller as it is.
        /// </exception>
        Task Upsert(T item, Expression<Func<T, object?>>? match = null, Expression<Func<T, object?>>? insertOnly = null, CancellationToken cancellationToken = default)
            => throw NotOffered(nameof(Upsert));

        /// <summary>
        ///     Inserts the item unless a row has its primary key:
        ///     <see cref="InsertIfNotExists(T, Expression{Func{T, object}}, CancellationToken)"/> with no match.
        /// </summary>
        /// <exception cref="NotSupportedException">The implementation does not offer the operation.</exception>
        Task<bool> InsertIfNotExists(T item, CancellationToken cancellationToken = default)
            => throw NotOffered(nameof(InsertIfNotExists));

        /// <summary>
        ///     Inserts the item unless a row matches it, and returns whether it was added. The row that was
        ///     there is left as it is. Two calls on the database at the same time on the same new row both
        ///     succeed, and one of them returns <c>true</c>; transactions and sessions are as for
        ///     <c>Upsert</c>.
        /// </summary>
        /// <param name="item">
        ///     The row. Added, it gets what <see cref="Insert(T, CancellationToken)"/> gives it: generated
        ///     keys and the identity. Not added, its key values are those it had before the call.
        /// </param>
        /// <param name="match">As in <see cref="Upsert(T, Expression{Func{T, object}}, Expression{Func{T, object}}, CancellationToken)"/>.</param>
        /// <param name="cancellationToken">Cancels the operation.</param>
        /// <exception cref="ArgumentException">The expression does not name columns, or a match value is null.</exception>
        /// <exception cref="InvalidOperationException">No <paramref name="match"/>, and <typeparamref name="T"/> has no key.</exception>
        /// <exception cref="NotSupportedException">As for <c>Upsert</c>.</exception>
        /// <exception cref="Exceptions.DatabaseException">As for <c>Upsert</c>.</exception>
        Task<bool> InsertIfNotExists(T item, Expression<Func<T, object?>>? match, CancellationToken cancellationToken = default)
            => throw NotOffered(nameof(InsertIfNotExists));

        /// <summary>Updates every non-key column of the row with the keys of the item. Returns the number of rows changed.</summary>
        Task<int> Update(T item, CancellationToken cancellationToken = default);

        /// <summary>Updates one non-key column of the row with the keys of the item.</summary>
        Task UpdateColumn<TValue>(T item, string columnName, TValue? value, CancellationToken cancellationToken = default);

        /// <summary>Deletes the row with the keys of the item. Returns the number of rows deleted.</summary>
        Task<int> Delete(T item, CancellationToken cancellationToken = default);

        /// <summary>Deletes the row with this key, for a type with exactly one. Returns the number of rows deleted.</summary>
        Task<int> DeleteKey(object key, CancellationToken cancellationToken = default);

        #endregion

        #region Query

        /// <summary>
        ///     The <c>SELECT</c> of the table, followed by <paramref name="sqlStatement"/> when there is
        ///     one, to be completed and run as raw SQL.
        /// </summary>
        Task<string> BuildSelectStatement(string? sqlStatement = null, CancellationToken cancellationToken = default);

        /// <summary>Every row of the table.</summary>
        Task<List<T>> Query(CancellationToken cancellationToken = default);

        /// <summary>
        ///     The rows whose columns equal the properties of <paramref name="filter"/>; every row when
        ///     it is <c>null</c>.
        /// </summary>
        /// <exception cref="ArgumentException"><paramref name="filter"/> is a <see cref="CancellationToken"/>.</exception>
        Task<List<T>> Query(object? filter, CancellationToken cancellationToken = default);

        /// <summary>
        ///     Every row of the table, handed over one at a time while the reader is still reading,
        ///     instead of being collected into a list first. Memory stays flat whatever the size of
        ///     the result, and the first rows arrive before the query is done.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///     The command and the data reader stay open for as long as the enumeration does, and are
        ///     disposed with it: when it reaches the end, when the caller leaves the loop early
        ///     (<c>break</c>, <c>return</c>, an exception), or when it is cancelled. Always enumerate
        ///     to the end or dispose the enumerator; an abandoned enumerator keeps the reader open.
        ///     </para>
        ///     <para>
        ///     A view of a database opens a connection when the enumeration starts and holds it until
        ///     the enumeration ends. A view of a session reads on the session's connection: a
        ///     connection runs one reader at a time (unless the provider offers multiple active result
        ///     sets and the connection string turns them on), so do not run another command on it from
        ///     inside the loop.
        ///     </para>
        ///     <para>
        ///     Nothing runs until the first row is requested. A column the type maps and the result
        ///     lacks fails on that first request, except on an empty result, which never looks at the
        ///     columns.
        ///     </para>
        /// </remarks>
        IAsyncEnumerable<T> QueryStream(CancellationToken cancellationToken = default);

        /// <summary><see cref="Query(object?, CancellationToken)"/>, one row at a time while the reader is reading.</summary>
        /// <remarks>See <see cref="QueryStream(CancellationToken)"/>.</remarks>
        /// <exception cref="ArgumentException"><paramref name="filter"/> is a <see cref="CancellationToken"/>.</exception>
        IAsyncEnumerable<T> QueryStream(object? filter, CancellationToken cancellationToken = default);

        /// <summary>The first row whose columns equal the properties of <paramref name="filter"/>, or the default of <typeparamref name="T"/>.</summary>
        /// <exception cref="ArgumentException"><paramref name="filter"/> is a <see cref="CancellationToken"/>.</exception>
        Task<T?> QuerySingle(object filter, CancellationToken cancellationToken = default);

        /// <summary>The row with this key, for a type with exactly one, or the default of <typeparamref name="T"/>.</summary>
        Task<T?> QueryKey(object key, CancellationToken cancellationToken = default);

        /// <summary>The rows with these keys, for a type with exactly one, in as many statements as it takes.</summary>
        Task<List<T>> QueryKeys(IEnumerable<object> keys, CancellationToken cancellationToken = default);

        /// <summary>True when a row has columns equal to the properties of <paramref name="filter"/>.</summary>
        /// <exception cref="ArgumentException"><paramref name="filter"/> is a <see cref="CancellationToken"/>.</exception>
        Task<bool> Exists(object filter, CancellationToken cancellationToken = default);

        #endregion

        private NotSupportedException NotOffered(string member)
            => new($"'{GetType().Name}' does not offer {member}: it was written before the member existed, or its source has no such operation.");
    }
}
