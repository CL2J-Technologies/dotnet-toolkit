
using System.Data;
using System.Data.Common;
using System.Runtime.CompilerServices;

namespace cl2j.Database.Databases
{
    public interface IDatabase
    {
        Task<DbConnection> CreateConnection();

        Task<int> Execute(string sql, object? param = null);

        Task<string> NewKey<T>();
        Task<T> Insert<T>(T t) where T : class;
        Task<T> Update<T>(T t) where T : class;
        Task Update<T, TValue>(T t, string columnName, TValue value) where T : class;
        Task DeleteKey<T>(object key) where T : class;

        Task<string> BuildSelectStatement<T>(string? sqlStatement = null);

        Task<List<T>> Query<T>();
        Task<List<T>> Query<T>(string sql, object? param = null);
        Task<List<T>> Query<T>(object? param);

        /// <summary>
        ///     <see cref="Query{T}()"/>, streamed: rows are handed over one at a time as they are read,
        ///     so memory stays flat whatever the size of the result.
        ///
        ///     <para>
        ///     The database opens a connection when the enumeration starts, and holds it, with the
        ///     command and the data reader, until the enumeration ends: at the last row, on an early
        ///     <c>break</c> or an exception, or on cancellation. Enumerate to the end or dispose the
        ///     enumerator (<c>await foreach</c> does) or the connection stays out of the pool. The
        ///     same goes for <see cref="QueryStream{T}(string, object?, CancellationToken)"/> and
        ///     <see cref="QueryStream{T}(object?, CancellationToken)"/>.
        ///     </para>
        ///
        ///     <para>
        ///     These members have default implementations so that a class implementing this interface
        ///     before streaming existed keeps compiling. The default does not stream: it awaits the
        ///     matching <c>Query</c> overload, buffers the whole result, then yields the rows, checking
        ///     the token before the query and between rows. <see cref="BaseDatabase"/> overrides them
        ///     with real streaming; an implementation that wants streaming does the same.
        ///     </para>
        /// </summary>
        IAsyncEnumerable<T> QueryStream<T>(CancellationToken cancellationToken = default)
            => Buffered(() => Query<T>(), cancellationToken);

        /// <inheritdoc cref="QueryStream{T}(CancellationToken)"/>
        IAsyncEnumerable<T> QueryStream<T>(string sql, object? param = null, CancellationToken cancellationToken = default)
            => Buffered(() => Query<T>(sql, param), cancellationToken);

        /// <inheritdoc cref="QueryStream{T}(CancellationToken)"/>
        IAsyncEnumerable<T> QueryStream<T>(object? param, CancellationToken cancellationToken = default)
            => Buffered(() => Query<T>(param), cancellationToken);

        private static async IAsyncEnumerable<T> Buffered<T>(Func<Task<List<T>>> query, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rows = await query();
            foreach (var row in rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return row;
            }
        }

        Task<T?> QuerySingle<T>(string sql, object? param = null);
        Task<T?> QuerySingle<T>(object param);

        Task<List<T>> QueryKeys<T>(IEnumerable<string> keys);

        Task<bool> Exists<T>(object param);

        /// <summary>
        ///     A session over a connection of this database, opened from the pool, with no
        ///     transaction. Disposing the session closes the connection.
        /// </summary>
        /// <remarks>
        ///     The session members have default implementations so that a class implementing this
        ///     interface before sessions existed keeps compiling. The default throws
        ///     <see cref="NotSupportedException"/>; <see cref="BaseDatabase"/> implements them.
        /// </remarks>
        /// <exception cref="NotSupportedException">The implementation offers no sessions.</exception>
        Task<IDatabaseSession> OpenSession(CancellationToken cancellationToken = default)
            => throw SessionsNotSupported(nameof(OpenSession));

        /// <summary>
        ///     A session over a connection of this database, opened from the pool, and a transaction
        ///     begun on it. <see cref="IDatabaseSession.Commit"/> commits it; disposing the session
        ///     without a commit rolls it back, then closes the connection.
        /// </summary>
        /// <remarks>See <see cref="OpenSession"/> for the default implementation.</remarks>
        /// <exception cref="NotSupportedException">The implementation offers no sessions.</exception>
        Task<IDatabaseSession> BeginTransaction(IsolationLevel isolationLevel = IsolationLevel.Unspecified, CancellationToken cancellationToken = default)
            => throw SessionsNotSupported(nameof(BeginTransaction));

        /// <summary>
        ///     A session over a connection, and optionally a transaction, that another library opened,
        ///     with the configuration of this database. The session never opens, closes, commits or
        ///     rolls back what it is given, and does not tie this database to the connection: another
        ///     holder of the connection sees no change.
        /// </summary>
        /// <remarks>See <see cref="OpenSession"/> for the default implementation.</remarks>
        /// <param name="connection">An open connection of a type the command builder of this database supports.</param>
        /// <param name="transaction">A transaction of <paramref name="connection"/> every operation runs in, or <c>null</c>.</param>
        /// <exception cref="ArgumentNullException"><paramref name="connection"/> is null.</exception>
        /// <exception cref="ArgumentException">
        ///     <paramref name="transaction"/> is not a transaction of <paramref name="connection"/>, or
        ///     the command builder of this database does not support the type of
        ///     <paramref name="connection"/>.
        /// </exception>
        /// <exception cref="NotSupportedException">The implementation offers no sessions.</exception>
        IDatabaseSession Use(DbConnection connection, DbTransaction? transaction = null)
            => throw SessionsNotSupported(nameof(Use));

        /// <summary>
        ///     A statement written as an interpolated string, every hole of which is sent as a
        ///     parameter, never as text: <c>db.Sql($"SELECT * FROM Orders WHERE Total &gt; {min}").Query&lt;Order&gt;()</c>.
        ///     Each operation of the statement opens a connection from the pool and closes it.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///     A distinct entry, not an overload of <see cref="Query{T}(string, object?)"/>: an
        ///     interpolated string passed to the <c>string</c> members keeps its meaning, its values
        ///     written into the text. See <see cref="SqlStatement"/> for the parameters, and
        ///     <see cref="SqlInterpolatedStringHandler"/> for the holes it refuses.
        ///     </para>
        ///     <para>
        ///     Never quote a hole: <c>'{x}'</c> is refused, the value being already a parameter. For
        ///     <c>LIKE</c>, put the <c>%</c> in the value: <c>LIKE {"%" + term + "%"}</c>.
        ///     </para>
        ///     <para>
        ///     The default implementation throws <see cref="NotSupportedException"/>, as for
        ///     <see cref="OpenSession"/>; <see cref="BaseDatabase"/> implements it.
        ///     </para>
        /// </remarks>
        /// <exception cref="ArgumentException">
        ///     A hole has a format specifier or an alignment, holds a collection, is quoted, or is
        ///     followed right away by another hole or by text that would continue its parameter name.
        /// </exception>
        /// <exception cref="NotSupportedException">The implementation does not offer it.</exception>
        SqlStatement Sql(ref SqlInterpolatedStringHandler sql)
            => throw SessionsNotSupported(nameof(Sql));

        private NotSupportedException SessionsNotSupported(string member)
            => new($"'{GetType().Name}' does not implement {nameof(IDatabase)}.{member}: derive from {nameof(BaseDatabase)}, or implement it.");
    }
}