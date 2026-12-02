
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
    }
}