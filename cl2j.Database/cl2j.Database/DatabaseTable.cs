using System.Data.Common;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;

namespace cl2j.Database
{
    /// <summary>
    ///     The operations of the library on one table holding <typeparamref name="T"/>: the default
    ///     one, or another named at run time. Made by <c>Table&lt;T&gt;()</c> on a
    ///     <see cref="DbConnection"/> or an <see cref="IDatabase"/>.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///     Each operation does what the <see cref="DbConnection"/> extension of the same name does,
    ///     with its type handlers, key generation and identity write-back. Raw SQL is not offered: the
    ///     library never rewrites it.
    ///     </para>
    ///     <para>
    ///     A view of a connection runs on that connection and in the transaction it was made with. A
    ///     view of a database opens a connection for each operation, closes it afterwards and logs a
    ///     failure as the database does. A view of a session runs on the session's connection, in its
    ///     transaction, with the configuration of its database; it checks the session before each
    ///     operation, never opens the connection, and logs a failure as the database does.
    ///     </para>
    ///     <para>
    ///     A view keeps the statements it builds, and may be used from several threads as far as its
    ///     connection may be. Making one costs little, but a view that is kept builds each statement
    ///     once.
    ///     </para>
    ///     <para>
    ///     A table other than the default one needs a command builder that derives from
    ///     <see cref="RelationalCommandBuilder"/>, as those of the provider packages do. One that does
    ///     not, or that overrides a statement method by type without the one that takes a
    ///     <see cref="TableDescriptor"/>, fails with a <see cref="Exceptions.DatabaseException"/>.
    ///     </para>
    /// </remarks>
    public sealed class DatabaseTable<T>
    {
        private readonly DbConnection? connection;
        private readonly IDatabase? database;
        private readonly DatabaseSession? session;
        private readonly DbTransaction? transaction;
        private readonly TableName? table;
        private readonly ViewStatements view;

        internal DatabaseTable(DbConnection connection, TableName? table, DbTransaction? transaction)
        {
            this.connection = connection;
            this.transaction = transaction;
            this.table = table;
            view = new ViewStatements(typeof(T), table);
        }

        internal DatabaseTable(IDatabase database, TableName? table)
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

        /// <inheritdoc cref="ConnectionExtensions.TableExists{T}(DbConnection)"/>
        public Task<bool> TableExists(CancellationToken cancellationToken = default)
            => Run(nameof(TableExists), c => ConnectionExtensions.TableExists(c, view, typeof(T), cancellationToken), cancellationToken);

        /// <inheritdoc cref="ConnectionExtensions.CreateTable{T}(DbConnection)"/>
        /// <remarks>
        ///     In a table other than the one the type declares, a <c>[ForeignKey]</c> constraint is given
        ///     a name made from its own and the table's: a server takes a constraint name once.
        /// </remarks>
        public Task CreateTable(CancellationToken cancellationToken = default)
            => Run(nameof(CreateTable), c => Done(ConnectionExtensions.CreateTable(c, view, typeof(T), cancellationToken)), cancellationToken);

        /// <summary>Creates the table when it is not there.</summary>
        public Task CreateTableIfRequired(CancellationToken cancellationToken = default)
            => Run(nameof(CreateTableIfRequired), async c =>
            {
                if (!await ConnectionExtensions.TableExists(c, view, typeof(T), cancellationToken))
                    await ConnectionExtensions.CreateTable(c, view, typeof(T), cancellationToken);
                return true;
            }, cancellationToken);

        /// <summary>Drops the table. Fails when it is not there.</summary>
        public Task DropTable(CancellationToken cancellationToken = default)
            => Run(nameof(DropTable), c => Done(ConnectionExtensions.DropTable(c, view, typeof(T), cancellationToken)), cancellationToken);

        /// <summary>Drops the table when it is there.</summary>
        public Task DropTableIfExists(CancellationToken cancellationToken = default)
            => Run(nameof(DropTableIfExists), async c =>
            {
                if (await ConnectionExtensions.TableExists(c, view, typeof(T), cancellationToken))
                    await ConnectionExtensions.DropTable(c, view, typeof(T), cancellationToken);
                return true;
            }, cancellationToken);

        #endregion

        #region Commands

        /// <inheritdoc cref="ConnectionExtensions.NewKey{T}(DbConnection)"/>
        public Task<string> NewKey(CancellationToken cancellationToken = default)
            => Run(nameof(NewKey), c => ConnectionExtensions.NewKey<T>(c, cancellationToken), cancellationToken);

        /// <summary>
        ///     A fresh value for the key of <typeparamref name="T"/> that has a key generator, from
        ///     that generator: the one <c>Insert</c> uses for a generated key, or the one a key the
        ///     caller supplies names for this. Nothing is reserved. <typeparamref name="TKey"/> is
        ///     the type the generator makes, or the type of the property when a type handler stores
        ///     the one as the other. On a view of a database that carries its command builder, as a
        ///     registered one does, the key is made in memory and no connection is opened.
        /// </summary>
        /// <exception cref="InvalidOperationException">
        ///     No key of <typeparamref name="T"/> has a key generator, more than one has, or the key
        ///     is not a <typeparamref name="TKey"/>.
        /// </exception>
        public Task<TKey> NewKey<TKey>(CancellationToken cancellationToken = default)
            => (database as BaseDatabase)?.CommandBuilder is { } commandBuilder
                ? InMemory(nameof(NewKey), () => ConnectionExtensions.NewKey<T, TKey>(commandBuilder), cancellationToken)
                : Run(nameof(NewKey), c => Task.FromResult(ConnectionExtensions.NewKey<T, TKey>(c.CommandBuilder)), cancellationToken);

        /// <summary>
        ///     Inserts the item, setting each key a key generator supplies and writing the identity the
        ///     server picked back onto it. Returns that identity as the server gave it.
        /// </summary>
        public Task<object?> Insert(T item, CancellationToken cancellationToken = default)
            => Run(nameof(Insert), c => ConnectionExtensions.Insert(c, view, item, cancellationToken), cancellationToken);

        /// <summary><see cref="Insert(T, CancellationToken)"/>, with what the server returned as a <typeparamref name="TOut"/>.</summary>
        public Task<TOut?> Insert<TOut>(T item, CancellationToken cancellationToken = default)
            => Run(nameof(Insert), async c =>
            {
                var result = await ConnectionExtensions.Insert(c, view, item, cancellationToken);
                return ConnectionExtensions.Returned<T, TOut>(c.CommandBuilder, result);
            }, cancellationToken);

        /// <summary>
        ///     Inserts the items with the provider's bulk path, setting each key a key generator supplies on every item.
        ///     No identity is read back.
        /// </summary>
        public Task BulkInsert(IEnumerable<T> items, CancellationToken cancellationToken = default)
            => Run(nameof(BulkInsert), c => Done(ConnectionExtensions.BulkInsert(c, view, items, cancellationToken)), cancellationToken);

        /// <summary>Updates every non-key column of the row with the keys of the item. Returns the number of rows changed.</summary>
        public Task<object?> Update(T item, CancellationToken cancellationToken = default)
            => Run(nameof(Update), c => ConnectionExtensions.Update(c, view, item, cancellationToken), cancellationToken);

        /// <summary>Updates one non-key column of the row with the keys of the item.</summary>
        public Task UpdateColumn<TValue>(T item, string columnName, TValue? value, CancellationToken cancellationToken = default)
            => Run(nameof(UpdateColumn), c => Done(ConnectionExtensions.UpdateColumn(c, view, item, columnName, value, cancellationToken)), cancellationToken);

        /// <summary>Deletes the row with the keys of the item. Returns the number of rows deleted.</summary>
        public Task<object?> Delete(T item, CancellationToken cancellationToken = default)
            => Run(nameof(Delete), c => ConnectionExtensions.Delete(c, view, item, cancellationToken), cancellationToken);

        /// <summary>Deletes the row with this key, for a type with exactly one. Returns the number of rows deleted.</summary>
        public Task<object?> DeleteKey(object key, CancellationToken cancellationToken = default)
            => Run(nameof(DeleteKey), c => ConnectionExtensions.DeleteKey<T>(c, view, key, cancellationToken), cancellationToken);

        #endregion

        #region Query

        /// <summary>
        ///     The <c>SELECT</c> of the table, followed by <paramref name="sqlStatement"/> when there is
        ///     one, to be completed and run as raw SQL.
        /// </summary>
        public Task<string> BuildSelectStatement(string? sqlStatement = null, CancellationToken cancellationToken = default)
        {
            //Nothing is sent, so a connection view has no reason to open its connection.
            if (connection is not null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Task.FromResult(Text(Context(connection)));
            }

            return Run(nameof(BuildSelectStatement), c => Task.FromResult(Text(c)), cancellationToken);

            string Text(OperationContext c)
            {
                var text = view.For(c.CommandBuilder).Select.Text;
                return sqlStatement is null ? text : text + " " + sqlStatement;
            }
        }

        /// <summary>Every row of the table.</summary>
        public Task<List<T>> Query(CancellationToken cancellationToken = default)
            => List(null, cancellationToken);

        /// <summary>
        ///     The rows whose columns equal the properties of <paramref name="filter"/>; every row when
        ///     it is <c>null</c>.
        /// </summary>
        /// <exception cref="ArgumentException"><paramref name="filter"/> is a <see cref="CancellationToken"/>.</exception>
        public Task<List<T>> Query(object? filter, CancellationToken cancellationToken = default)
        {
            RefuseToken(filter);
            return List(filter, cancellationToken);
        }

        /// <summary>Every row of the table, one at a time while the reader is reading.</summary>
        /// <remarks>See <see cref="ConnectionExtensions.QueryStream{T}(DbConnection, object?)"/>.</remarks>
        public IAsyncEnumerable<T> QueryStream(CancellationToken cancellationToken = default)
            => Stream(null, cancellationToken);

        /// <summary><see cref="Query(object?, CancellationToken)"/>, one row at a time while the reader is reading.</summary>
        /// <remarks>See <see cref="ConnectionExtensions.QueryStream{T}(DbConnection, object?)"/>.</remarks>
        /// <exception cref="ArgumentException"><paramref name="filter"/> is a <see cref="CancellationToken"/>.</exception>
        public IAsyncEnumerable<T> QueryStream(object? filter, CancellationToken cancellationToken = default)
        {
            RefuseToken(filter);
            return Stream(filter, cancellationToken);
        }

        /// <summary>The first row whose columns equal the properties of <paramref name="filter"/>, or the default of <typeparamref name="T"/>.</summary>
        /// <exception cref="ArgumentException"><paramref name="filter"/> is a <see cref="CancellationToken"/>.</exception>
        public Task<T?> QuerySingle(object filter, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(filter);
            RefuseToken(filter);

            return Run(nameof(QuerySingle), c => ConnectionExtensions.QuerySingle<T>(c, view, filter, cancellationToken), cancellationToken);
        }

        /// <summary>The row with this key, for a type with exactly one, or the default of <typeparamref name="T"/>.</summary>
        public Task<T?> QueryKey(object key, CancellationToken cancellationToken = default)
            => Run(nameof(QueryKey), c => ConnectionExtensions.QueryKey<T>(c, view, key, cancellationToken), cancellationToken);

        /// <summary>The rows with these keys, for a type with exactly one, in as many statements as it takes.</summary>
        public Task<List<T>> QueryKeys(IEnumerable<object> keys, CancellationToken cancellationToken = default)
            => Run(nameof(QueryKeys), c => ConnectionExtensions.QueryKeys<T>(c, view, keys, cancellationToken), cancellationToken);

        /// <summary>True when a row has columns equal to the properties of <paramref name="filter"/>.</summary>
        /// <exception cref="ArgumentException"><paramref name="filter"/> is a <see cref="CancellationToken"/>.</exception>
        public Task<bool> Exists(object filter, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(filter);
            RefuseToken(filter);

            return Run(nameof(Exists), async c => await ConnectionExtensions.QuerySingle<T>(c, view, filter, cancellationToken) is not null, cancellationToken);
        }

        #endregion

        #region Private

        private Task<List<T>> List(object? filter, CancellationToken cancellationToken)
            => Run(nameof(Query), c => ConnectionExtensions.ReadRows<T>(c, Select(c, filter), filter, true, cancellationToken), cancellationToken);

        private IAsyncEnumerable<T> Stream(object? filter, CancellationToken cancellationToken)
        {
            if (connection is not null)
                return Rows(Context(connection));

            if (session is not null)
                return DatabaseStream.Logged(Rows(session.Context), ex => Log(ex, nameof(QueryStream)), cancellationToken);

            return DatabaseStream.Over(database!.CreateConnection, c => Rows(Context(c)), ex => Log(ex, nameof(QueryStream)), cancellationToken);

            IAsyncEnumerable<T> Rows(OperationContext c)
                => ConnectionExtensions.StreamRows<T>(c, Select(c, filter), filter, true, cancellationToken);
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
            if (connection is not null)
            {
                await ConnectionExtensions.EnsureConnectionOpen(connection, cancellationToken);
                return await run(Context(connection));
            }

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
                using var opened = await database!.CreateConnection();
                await ConnectionExtensions.EnsureConnectionOpen(opened, cancellationToken);
                return await run(Context(opened));
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                Log(ex, operation);
                throw;
            }
        }

        //What an operation runs with. A view of a database that carries a command builder, as a
        //registered one does, hands over its own, with its options and logger: nothing is looked up
        //from the connection. Any other view reads them from the connection, in its transaction.
        private OperationContext Context(DbConnection c)
            => (database as BaseDatabase)?.ContextOf(c) ?? OperationContext.Of(c, transaction);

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
            => (session?.Database ?? database as BaseDatabase)?.LogFailure(ex, $"Database.Table<{typeof(T).Name}>.{operation}", table is null ? string.Empty : $"\n\ttable={table.Name}\n\tschema={table.Schema}");

        #endregion
    }
}
