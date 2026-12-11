using System.Data.Common;

namespace cl2j.Database.Databases
{
    /// <summary>
    ///     A connection held for several operations, with or without a transaction: the table and
    ///     raw SQL operations of the database, bound to one connection and its transaction. Made by
    ///     <see cref="IDatabase.OpenSession"/>, <see cref="IDatabase.BeginTransaction"/> or
    ///     <see cref="IDatabase.Use"/>.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///     Ownership: whoever opened the connection closes it. A session from
    ///     <see cref="IDatabase.OpenSession"/> or <see cref="IDatabase.BeginTransaction"/> owns its
    ///     connection and closes it when disposed; one from <see cref="IDatabase.BeginTransaction"/>
    ///     disposed without <see cref="Commit"/> rolls its transaction back first. A session from
    ///     <see cref="IDatabase.Use"/> never opens, closes, commits or rolls back the connection and
    ///     transaction it was given.
    ///     </para>
    ///     <para>
    ///     Before each operation the session checks that its connection is open and that a
    ///     transaction it holds has not ended: still attached to the connection, and still answering.
    ///     It never reopens a connection. A connection closed, or a transaction committed, rolled back
    ///     or disposed, by another holder fails the next operation with a
    ///     <see cref="Exceptions.DatabaseException"/> that says which one ended; where the provider
    ///     shows the end only by refusing to answer, its own exception is the inner one.
    ///     </para>
    ///     <para>
    ///     Not thread-safe: run one operation at a time, and finish enumerating a
    ///     <see cref="QueryStream{T}"/> before the next. A connection runs one command at a time.
    ///     </para>
    ///     <para>
    ///     Once disposed, every operation of the session, and of a <see cref="Table{T}()"/> view made
    ///     from it, throws <see cref="ObjectDisposedException"/>.
    ///     </para>
    /// </remarks>
    public interface IDatabaseSession : IAsyncDisposable
    {
        /// <summary>The connection every operation runs on, to hand to another library.</summary>
        DbConnection Connection { get; }

        /// <summary>
        ///     The transaction every operation runs in, to hand to another library with
        ///     <see cref="Connection"/>; <c>null</c> when the session has none, and once
        ///     <see cref="Commit"/> or <see cref="Rollback"/> has ended it.
        /// </summary>
        DbTransaction? Transaction { get; }

        /// <summary>
        ///     The default table of <typeparamref name="T"/>, with the configuration of the session's
        ///     database, on the session's connection and in its transaction.
        /// </summary>
        DatabaseTable<T> Table<T>();

        /// <summary>Another table holding <typeparamref name="T"/>, on the session's connection and in its transaction.</summary>
        /// <param name="name">The name of the table, as one identifier: a dot is part of it. It is quoted, whatever it holds.</param>
        /// <param name="schema">Its schema; <c>null</c> for the default one of the server.</param>
        /// <exception cref="ArgumentException">The name is blank, or a schema is given and is blank.</exception>
        DatabaseTable<T> Table<T>(string name, string? schema = null);

        /// <summary>The rows of a raw SQL query, with the properties of <paramref name="param"/> as its parameters.</summary>
        Task<List<T>> Query<T>(string sql, object? param = null, CancellationToken cancellationToken = default);

        /// <summary>The first row of a raw SQL query, or the default of <typeparamref name="T"/>.</summary>
        Task<T?> QuerySingle<T>(string sql, object? param = null, CancellationToken cancellationToken = default);

        /// <summary>
        ///     <see cref="Query{T}"/>, one row at a time while the reader is reading. Nothing runs until
        ///     the first row is requested. Enumerate to the end or dispose the enumerator before the
        ///     next operation of the session: the reader holds the connection meanwhile.
        /// </summary>
        IAsyncEnumerable<T> QueryStream<T>(string sql, object? param = null, CancellationToken cancellationToken = default);

        /// <summary>Runs a raw SQL statement. Returns the number of rows affected, as the provider reports it.</summary>
        Task<int> Execute(string sql, object? param = null, CancellationToken cancellationToken = default);

        /// <summary>
        ///     Commits the transaction of a session from <see cref="IDatabase.BeginTransaction"/>. The
        ///     session then has no transaction: a further operation fails.
        /// </summary>
        /// <exception cref="InvalidOperationException">
        ///     The session has no transaction of its own (it comes from
        ///     <see cref="IDatabase.OpenSession"/> or <see cref="IDatabase.Use"/>), or the transaction
        ///     is already finished.
        /// </exception>
        Task Commit(CancellationToken cancellationToken = default);

        /// <summary>
        ///     Rolls back the transaction of a session from <see cref="IDatabase.BeginTransaction"/>.
        ///     The session then has no transaction: a further operation fails.
        /// </summary>
        /// <exception cref="InvalidOperationException">As for <see cref="Commit"/>.</exception>
        Task Rollback(CancellationToken cancellationToken = default);

        /// <summary>
        ///     A statement written as an interpolated string, every hole of which is sent as a
        ///     parameter, never as text, run on the session's connection and in its transaction. See
        ///     <see cref="IDatabase.Sql"/>. Never quote a hole: <c>'{x}'</c> is refused, the value
        ///     being already a parameter. For <c>LIKE</c>, put the <c>%</c> in the value:
        ///     <c>LIKE {"%" + term + "%"}</c>.
        /// </summary>
        /// <remarks>
        ///     The default implementation throws <see cref="NotSupportedException"/>, so that a class
        ///     implementing this interface before <c>Sql</c> existed keeps compiling. The sessions of
        ///     <see cref="BaseDatabase"/> implement it.
        /// </remarks>
        /// <exception cref="ArgumentException">
        ///     A hole has a format specifier or an alignment, holds a collection, is quoted, or is
        ///     followed right away by another hole or by text that would continue its parameter name.
        /// </exception>
        /// <exception cref="ObjectDisposedException">The session is disposed.</exception>
        /// <exception cref="NotSupportedException">The implementation does not offer it.</exception>
        SqlStatement Sql(ref SqlInterpolatedStringHandler sql)
            => throw new NotSupportedException($"'{GetType().Name}' does not implement {nameof(IDatabaseSession)}.{nameof(Sql)}: use a session of {nameof(BaseDatabase)}, or implement it.");
    }
}
