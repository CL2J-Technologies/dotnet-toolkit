using cl2j.Database.Databases;

namespace cl2j.Database
{
    /// <summary>
    ///     Where a <see cref="SqlStatement"/> runs: a database, which opens a connection from the pool
    ///     for each operation, or a session, on its connection and in its transaction. Each renders the
    ///     statement with its own command builder, never one looked up from the connection, and logs a
    ///     failure as its own raw SQL does.
    /// </summary>
    internal interface ISqlTarget
    {
        /// <summary>Renders <paramref name="statement"/> and runs <paramref name="work"/> with it.</summary>
        Task<TResult> Run<TResult>(SqlStatement statement, string operation, Func<OperationContext, RenderedSql, Task<TResult>> work, CancellationToken cancellationToken);

        /// <summary>Renders <paramref name="statement"/> and streams <paramref name="rows"/> with it.</summary>
        IAsyncEnumerable<T> Stream<T>(SqlStatement statement, string operation, Func<OperationContext, RenderedSql, IAsyncEnumerable<T>> rows, CancellationToken cancellationToken);
    }
}
