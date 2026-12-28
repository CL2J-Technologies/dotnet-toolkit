using System.Data.Common;
using System.Runtime.CompilerServices;

namespace cl2j.Database.Databases
{
    internal static class DatabaseStream
    {
        /// <summary>
        ///     Opens a connection, streams <paramref name="query"/> over it, and releases the enumerator
        ///     and the connection when the enumeration ends, whether it ran to the end, was left early,
        ///     failed or was cancelled. A failure is handed to <paramref name="log"/> and rethrown,
        ///     except a cancellation the caller asked for, which is not a failure.
        /// </summary>
        public static async IAsyncEnumerable<T> Over<T>(Func<Task<DbConnection>> open, Func<DbConnection, IAsyncEnumerable<T>> query, Action<Exception> log, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            DbConnection? connection = null;
            IAsyncEnumerator<T>? enumerator = null;
            try
            {
                try
                {
                    connection = await open();
                    enumerator = query(connection).GetAsyncEnumerator(cancellationToken);
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    log(ex);
                    throw;
                }

                while (true)
                {
                    try
                    {
                        if (!await enumerator.MoveNextAsync())
                            yield break;
                    }
                    catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                    {
                        log(ex);
                        throw;
                    }

                    yield return enumerator.Current;
                }
            }
            finally
            {
                if (enumerator is not null)
                    await enumerator.DisposeAsync();
                if (connection is not null)
                    await connection.DisposeAsync();
            }
        }

        /// <summary>
        ///     Streams <paramref name="rows"/> on a connection the caller holds, which is left as it
        ///     is: a failure is handed to <paramref name="log"/> and rethrown, except a cancellation
        ///     the caller asked for, which is not a failure.
        /// </summary>
        public static async IAsyncEnumerable<T> Logged<T>(IAsyncEnumerable<T> rows, Action<Exception> log, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await using var enumerator = rows.GetAsyncEnumerator(cancellationToken);
            while (true)
            {
                try
                {
                    if (!await enumerator.MoveNextAsync())
                        yield break;
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    log(ex);
                    throw;
                }

                yield return enumerator.Current;
            }
        }
    }
}
