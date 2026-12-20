using System.Data.Common;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;

namespace cl2j.Database
{
    /// <summary>The operations of the library on one table: what <see cref="IDatabaseTable{T}"/> documents.</summary>
    internal sealed class DatabaseTable<T> : IDatabaseTable<T>
    {
        //One of the two is set.
        private readonly BaseDatabase? database;
        private readonly DatabaseSession? session;
        private readonly TableName? table;
        private readonly ViewStatements view;

        internal DatabaseTable(BaseDatabase database, TableName? table)
        {
            this.database = database;
            this.table = table;
            view = new ViewStatements(typeof(T), table);
        }

        internal DatabaseTable(DatabaseSession session, TableName? table)
        {
            this.session = session;
            this.table = table;
            view = new ViewStatements(typeof(T), table);
        }

        #region DDL

        public Task<bool> TableExists(CancellationToken cancellationToken = default)
            => Run(nameof(TableExists), c => ConnectionExtensions.TableExists(c, view, cancellationToken), cancellationToken);

        public Task CreateTable(CancellationToken cancellationToken = default)
            => Run(nameof(CreateTable), c => Done(ConnectionExtensions.CreateTable(c, view, cancellationToken)), cancellationToken);

        public Task CreateTableIfRequired(CancellationToken cancellationToken = default)
            => Run(nameof(CreateTableIfRequired), async c =>
            {
                if (!await ConnectionExtensions.TableExists(c, view, cancellationToken))
                    await ConnectionExtensions.CreateTable(c, view, cancellationToken);
                return true;
            }, cancellationToken);

        public Task DropTable(CancellationToken cancellationToken = default)
            => Run(nameof(DropTable), c => Done(ConnectionExtensions.DropTable(c, view, cancellationToken)), cancellationToken);

        public Task DropTableIfExists(CancellationToken cancellationToken = default)
            => Run(nameof(DropTableIfExists), async c =>
            {
                if (await ConnectionExtensions.TableExists(c, view, cancellationToken))
                    await ConnectionExtensions.DropTable(c, view, cancellationToken);
                return true;
            }, cancellationToken);

        #endregion

        #region Commands

        public Task<string> NewKey(CancellationToken cancellationToken = default)
            => Run(nameof(NewKey), c => ConnectionExtensions.NewKey<T>(c, cancellationToken), cancellationToken);

        public Task<TKey> NewKey<TKey>(CancellationToken cancellationToken = default)
            => database is not null
                ? InMemory(nameof(NewKey), () => ConnectionExtensions.NewKey<T, TKey>(database.CommandBuilder), cancellationToken)
                : Run(nameof(NewKey), c => Task.FromResult(ConnectionExtensions.NewKey<T, TKey>(c.CommandBuilder)), cancellationToken);

        public Task<object?> Insert(T item, CancellationToken cancellationToken = default)
            => Run(nameof(Insert), c => ConnectionExtensions.Insert(c, view, item, cancellationToken), cancellationToken);

        public Task<TOut?> Insert<TOut>(T item, CancellationToken cancellationToken = default)
            => Run(nameof(Insert), async c =>
            {
                var result = await ConnectionExtensions.Insert(c, view, item, cancellationToken);
                return ConnectionExtensions.Returned<T, TOut>(c.CommandBuilder, result);
            }, cancellationToken);

        public Task BulkInsert(IEnumerable<T> items, CancellationToken cancellationToken = default)
            => Run(nameof(BulkInsert), c => Done(ConnectionExtensions.BulkInsert(c, view, items, cancellationToken)), cancellationToken);

        public Task<int> Update(T item, CancellationToken cancellationToken = default)
            => Run(nameof(Update), c => ConnectionExtensions.Update(c, view, item, cancellationToken), cancellationToken);

        public Task UpdateColumn<TValue>(T item, string columnName, TValue? value, CancellationToken cancellationToken = default)
            => Run(nameof(UpdateColumn), c => Done(ConnectionExtensions.UpdateColumn(c, view, item, columnName, value, cancellationToken)), cancellationToken);

        public Task<int> Delete(T item, CancellationToken cancellationToken = default)
            => Run(nameof(Delete), c => ConnectionExtensions.Delete(c, view, item, cancellationToken), cancellationToken);

        public Task<int> DeleteKey(object key, CancellationToken cancellationToken = default)
            => Run(nameof(DeleteKey), c => ConnectionExtensions.DeleteKey<T>(c, view, key, cancellationToken), cancellationToken);

        #endregion

        #region Query

        public Task<string> BuildSelectStatement(string? sqlStatement = null, CancellationToken cancellationToken = default)
        {
            return Run(nameof(BuildSelectStatement), c => Task.FromResult(Text(c)), cancellationToken);

            string Text(OperationContext c)
            {
                var text = view.For(c.CommandBuilder).Select.Text;
                return sqlStatement is null ? text : text + " " + sqlStatement;
            }
        }

        public Task<List<T>> Query(CancellationToken cancellationToken = default)
            => List(null, cancellationToken);

        public Task<List<T>> Query(object? filter, CancellationToken cancellationToken = default)
        {
            RefuseToken(filter);
            return List(filter, cancellationToken);
        }

        public IAsyncEnumerable<T> QueryStream(CancellationToken cancellationToken = default)
            => Stream(null, cancellationToken);

        public IAsyncEnumerable<T> QueryStream(object? filter, CancellationToken cancellationToken = default)
        {
            RefuseToken(filter);
            return Stream(filter, cancellationToken);
        }

        public Task<T?> QuerySingle(object filter, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(filter);
            RefuseToken(filter);

            return Run(nameof(QuerySingle), c => ConnectionExtensions.QuerySingle<T>(c, view, filter, cancellationToken), cancellationToken);
        }

        public Task<T?> QueryKey(object key, CancellationToken cancellationToken = default)
            => Run(nameof(QueryKey), c => ConnectionExtensions.QueryKey<T>(c, view, key, cancellationToken), cancellationToken);

        public Task<List<T>> QueryKeys(IEnumerable<object> keys, CancellationToken cancellationToken = default)
            => Run(nameof(QueryKeys), c => ConnectionExtensions.QueryKeys<T>(c, view, keys, cancellationToken), cancellationToken);

        public Task<bool> Exists(object filter, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(filter);
            RefuseToken(filter);

            return Run(nameof(Exists), async c => await ConnectionExtensions.QuerySingle<T>(c, view, filter, cancellationToken) is not null, cancellationToken);
        }

        #endregion

        #region Private

        private Task<List<T>> List(object? filter, CancellationToken cancellationToken)
            => Run(nameof(Query), c => ConnectionExtensions.ReadRows<T>(c, Select(c, filter), filter, view.For(c.CommandBuilder).Descriptor, cancellationToken), cancellationToken);

        private IAsyncEnumerable<T> Stream(object? filter, CancellationToken cancellationToken)
        {
            if (session is not null)
                return DatabaseStream.Logged(Rows(session.Context), ex => Log(ex, nameof(QueryStream)), cancellationToken);

            var owner = database!;
            return DatabaseStream.Over(owner.OpenConnection, c => Rows(owner.ContextOf(c)), ex => Log(ex, nameof(QueryStream)), cancellationToken);

            IAsyncEnumerable<T> Rows(OperationContext c)
                => ConnectionExtensions.StreamRows<T>(c, Select(c, filter), filter, view.For(c.CommandBuilder).Descriptor, cancellationToken);
        }

        private string Select(OperationContext c, object? filter)
        {
            var statements = view.For(c.CommandBuilder);
            return (filter is null ? statements.Select : statements.SelectBy(filter.GetType())).Text;
        }

        //Bound as a filter it would be read as one: a WHERE over the properties of the token.
        private static void RefuseToken(object? filter)
        {
            if (filter is CancellationToken)
                throw new ArgumentException("A CancellationToken is not a filter. Pass it as the cancellationToken argument.", nameof(filter));
        }

        private static async Task<bool> Done(Task task)
        {
            await task;
            return true;
        }

        private async Task<TResult> Run<TResult>(string operation, Func<OperationContext, Task<TResult>> run, CancellationToken cancellationToken)
        {
            if (session is not null)
            {
                //The session's check, as each operation that sends a command runs it again: an
                //operation that sends none (BuildSelectStatement, NewKey<TKey>) is refused too once
                //the session is disposed or its transaction is finished.
                try
                {
                    await session.Check(cancellationToken);
                    return await run(session.Context);
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    Log(ex, operation);
                    throw;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var opened = await database!.OpenConnection();
                await ConnectionExtensions.EnsureConnectionOpen(opened, cancellationToken);
                return await run(database.ContextOf(opened));
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                Log(ex, operation);
                throw;
            }
        }

        //Work a view of a database does without a connection: cancelled and logged as Run is.
        private Task<TResult> InMemory<TResult>(string operation, Func<TResult> run, CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested)
                return Task.FromCanceled<TResult>(cancellationToken);

            try
            {
                return Task.FromResult(run());
            }
            catch (Exception ex)
            {
                Log(ex, operation);
                return Task.FromException<TResult>(ex);
            }
        }

        private void Log(Exception ex, string operation)
            => (session?.Database ?? database!).LogFailure(ex, $"Database.Table<{typeof(T).Name}>.{operation}", table is null ? string.Empty : $"\n\ttable={table.Name}\n\tschema={table.Schema}");

        #endregion
    }
}
