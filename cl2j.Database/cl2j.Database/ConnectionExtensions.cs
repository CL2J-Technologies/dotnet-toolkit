using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;
using cl2j.Database.Exceptions;
using cl2j.Database.Helpers;
using cl2j.Database.TypeHandlers;
using cl2j.Tooling.Exceptions;
using Microsoft.Extensions.Logging;

namespace cl2j.Database
{
    public static class ConnectionExtensions
    {
        /// <summary>
        ///     The logger the <c>DbConnection</c> extensions fall back to for a connection that was
        ///     not opened by a database registered through dependency injection.
        /// </summary>
        [Obsolete("Static configuration is replaced by dependency injection: register the provider with services.AddSqlServerDatabase(...), AddMySqlDatabase(...) or AddPostgreSqlDatabase(...) and open connections with IDatabase.CreateConnection(), which carry their own logger. This member is kept until the next major version.")]
        public static ILogger? Logger { get; set; }

        /// <summary>
        ///     The options the <c>DbConnection</c> extensions fall back to for a connection that was
        ///     not opened by a database registered through dependency injection.
        /// </summary>
        [Obsolete("Static configuration is replaced by dependency injection: register the provider with services.AddSqlServerDatabase(...), AddMySqlDatabase(...) or AddPostgreSqlDatabase(...) and open connections with IDatabase.CreateConnection(), which carry their own options. This member is kept until the next major version.")]
        public static DatabaseOptions DatabaseOptions { get; set; } = new();

        //No DefaultIgnoreCondition: every property is written. WhenWritingDefault used to skip a
        //value equal to its type's default, so Count = 0 on a class whose initializer is 3 was
        //stored as {} and read back as 3, silently.
        public static readonly JsonSerializerOptions JsonSerializeOptions = new()
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        /// <summary>
        ///     <see cref="CommandBehavior.SequentialAccess"/> is deliberately absent from both.
        ///
        ///     <para>
        ///     It requires columns to be read in ascending ordinal order and forbids going back,
        ///     which is incompatible with binding by name: a SELECT that lists columns in an order
        ///     other than the type declares makes descriptor order and ordinal order disagree, and
        ///     the read fails with "you may only read from column ordinal N or greater". See issue
        ///     #25.
        ///     </para>
        ///
        ///     <para>
        ///     It also bought nothing here. Sequential access pays off when a reader skips columns
        ///     or streams large ones without buffering the row; this library materialises every
        ///     column of every row into an object, so it never skips and never streams.
        ///     </para>
        /// </summary>
        private const CommandBehavior ReadBehavior = CommandBehavior.SingleResult;

        private const CommandBehavior ReadSingleBehavior = CommandBehavior.SingleResult | CommandBehavior.SingleRow;

        #region Helpers

        public static string ToJsonString<T>(T value)
        {
            return JsonSerializer.Serialize(value, JsonSerializeOptions);
        }

        #endregion

        #region DDL

        public static async Task<bool> TableExists<T>(this DbConnection connection)
            => await TableExists(connection, typeof(T), CancellationToken.None);

        public static async Task<bool> TableExists(this DbConnection connection, Type type, CancellationToken cancellationToken, DbTransaction? transaction = null)
            => await TableExists(await Opened(connection, transaction, cancellationToken), null, type, cancellationToken);

        //The operations are written once, for the DbConnection extensions, the database and
        //DatabaseTable<T>, and take what they run with from their caller (OperationContext): its
        //connection, transaction and command builder. A view passes its statements, the others none.
        internal static async Task<bool> TableExists(OperationContext context, ViewStatements? view, Type type, CancellationToken cancellationToken)
        {
            await context.Prepare(cancellationToken);

            var commandBuilder = context.CommandBuilder;
            var statement = view?.For(commandBuilder).TableExists ?? commandBuilder.GetTableExistsStatement(type);
            context.Trace(statement.Text);

            //No catch. This asks the catalog a question and reports the answer; a dropped
            //connection, a timeout or a permission problem is not an answer and must not be
            //reported as "the table does not exist". Swallowing them meant CreateTableIfRequired
            //would try to create a table that was already there.
            await using var cmd = context.CreateCommand(statement.Text);
            cmd.CreateStatementParameters(statement, commandBuilder);

            var result = await cmd.ExecuteScalarAsync(cancellationToken);

            return result is not null && Convert.ToInt32(result, CultureInfo.InvariantCulture) == 1;
        }

        public static async Task CreateTable<T>(this DbConnection connection)
            => await CreateTable(connection, typeof(T), CancellationToken.None);

        public static async Task CreateTable(this DbConnection connection, Type type, CancellationToken cancellationToken, DbTransaction? transaction = null)
            => await CreateTable(await Opened(connection, transaction, cancellationToken), null, type, cancellationToken);

        internal static async Task CreateTable(OperationContext context, ViewStatements? view, Type type, CancellationToken cancellationToken)
        {
            await context.Prepare(cancellationToken);

            var commandBuilder = context.CommandBuilder;
            var statement = view?.For(commandBuilder).CreateTable ?? commandBuilder.GetCreateTableStatement(type);
            context.Trace(statement.Text);

            await using var cmd = context.CreateCommand(statement.Text);
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }

        public static async Task CreateTableIfRequired<T>(this DbConnection connection)
        {
            if (!await connection.TableExists<T>())
                await CreateTable(connection, typeof(T), CancellationToken.None);
        }

        public static async Task DropTable<T>(this DbConnection connection)
            => await DropTable(connection, typeof(T), CancellationToken.None);

        public static async Task DropTable(this DbConnection connection, Type type, CancellationToken cancellationToken, DbTransaction? transaction = null)
            => await DropTable(await Opened(connection, transaction, cancellationToken), null, type, cancellationToken);

        internal static async Task DropTable(OperationContext context, ViewStatements? view, Type type, CancellationToken cancellationToken)
        {
            await context.Prepare(cancellationToken);

            var commandBuilder = context.CommandBuilder;
            var statement = view?.For(commandBuilder).DropTable ?? commandBuilder.GetDropTableStatement(type);
            context.Trace(statement.Text);

            //No catch either. An empty one made a failed drop indistinguishable from a successful
            //one, so a table that could not be dropped — held by another session, or not there at
            //all — reported success. DropTableIfExists is where "only if it is there" belongs.
            await using var cmd = context.CreateCommand(statement.Text);
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }

        public static async Task DropTableIfExists<T>(this DbConnection connection)
            => await DropTableIfExists(connection, typeof(T), CancellationToken.None);

        public static async Task DropTableIfExists(this DbConnection connection, Type type, CancellationToken cancellationToken, DbTransaction? transaction = null)
        {
            await EnsureConnectionOpen(connection, cancellationToken);

            if (await connection.TableExists(type, cancellationToken, transaction))
                await DropTable(connection, type, cancellationToken, transaction);
        }

        #endregion DDL

        #region Commands

        /// <summary>
        ///     A fresh key for <typeparamref name="T"/>, from the same generator and with the same
        ///     <c>KeyPrefix</c> that <c>Insert</c> uses for an <c>AutoGeneratedKey</c>. The key
        ///     column is the first <c>SelfGeneratedKey</c> one, else the first
        ///     <c>AutoGeneratedKey</c> one.
        ///
        ///     <para>
        ///     Nothing is reserved. For a <c>SelfGeneratedKey</c> entity this is how the caller gets
        ///     the value to set before <c>Insert</c>, which sends it as is. For an
        ///     <c>AutoGeneratedKey</c> entity <c>Insert</c> still replaces the property with a key of
        ///     its own, so the value is for use outside <c>Insert</c> (raw SQL, correlation).
        ///     </para>
        /// </summary>
        /// <exception cref="DatabaseException">
        ///     <typeparamref name="T"/> has no key with a key generator (an identity, a Guid and a
        ///     caller-supplied <c>Key</c> have nothing to generate).
        /// </exception>
        /// <exception cref="InvalidOperationException">
        ///     The key generator makes keys of another type than <c>string</c>: use
        ///     <c>DatabaseTable&lt;T&gt;.NewKey&lt;TKey&gt;</c>.
        /// </exception>
        public static async Task<string> NewKey<T>(this DbConnection connection)
            => await NewKey<T>(await Opened(connection, null, CancellationToken.None), CancellationToken.None);

        internal static async Task<string> NewKey<T>(OperationContext context, CancellationToken cancellationToken)
        {
            await context.Prepare(cancellationToken);

            var tableDescriptor = TableDescriptorFactory.Create(typeof(T), context.CommandBuilder.DatabaseFormatter);

            //The 6.7 order: a key the caller supplies (SelfGeneratedKey) before a generated one
            //(AutoGeneratedKey).
            var key = tableDescriptor.Keys.FirstOrDefault(k => k.KeyGenerator is not null && k.KeySource == Keys.KeySource.Caller)
                ?? tableDescriptor.Keys.FirstOrDefault(k => k.KeyGenerator is not null)
                ?? throw new DatabaseException($"No autogenerated key defined for '{typeof(T).Name}'");

            if (key.KeyGenerator!.KeyType != Types.TypeString)
                throw new InvalidOperationException($"The key {typeof(T).Name}.{key.Property.Name} is made as a '{key.KeyGenerator.KeyType.Name}', not a string: use DatabaseTable<T>.NewKey<TKey>.");

            return (string)NewGeneratedKey(key);
        }

        /// <summary>
        ///     A fresh value for the one key of <typeparamref name="T"/> that has a key generator, as
        ///     a <typeparamref name="TKey"/>: the type the generator makes, or the type of the
        ///     property when a type handler turns the one into the other. Nothing is reserved. The key
        ///     is made in memory from the descriptor <paramref name="commandBuilder"/> gives, so no
        ///     connection is needed.
        /// </summary>
        /// <exception cref="InvalidOperationException">
        ///     No key, or more than one, has a key generator, or the key is not a <typeparamref name="TKey"/>.
        /// </exception>
        internal static TKey NewKey<T, TKey>(ICommandBuilder commandBuilder)
        {
            var tableDescriptor = TableDescriptorFactory.Create(typeof(T), commandBuilder.DatabaseFormatter);

            var keys = tableDescriptor.Keys.Where(k => k.KeyGenerator is not null).ToList();
            if (keys.Count == 0)
                throw new InvalidOperationException($"'{typeof(T).Name}' has no key generator: no key has one, so NewKey has nothing to make.");
            if (keys.Count > 1)
                throw new InvalidOperationException($"'{typeof(T).Name}' has {keys.Count} keys with a key generator ({string.Join(", ", keys.Select(k => k.Property.Name))}): NewKey makes the key of one.");

            var key = keys[0];
            var value = NewGeneratedKey(key);
            if (value is TKey typed)
                return typed;
            if (ToPropertyValue(key, value) is TKey converted)
                return converted;

            throw new InvalidOperationException($"The key {typeof(T).Name}.{key.Property.Name} is a '{key.Property.PropertyType.Name}' made as a '{key.KeyGenerator!.KeyType.Name}', not a '{typeof(TKey).Name}'.");
        }

        public static async Task Insert<TIn>(this DbConnection connection, TIn item)
            => await Insert(connection, item, CancellationToken.None);

        public static async Task<TOut?> Insert<TIn, TOut>(this DbConnection connection, TIn item)
        {
            var context = await Opened(connection, null, CancellationToken.None);
            var result = await Insert(context, null, item, CancellationToken.None);

            return Returned<TIn, TOut>(context.CommandBuilder, result);
        }

        //What an insert returned, as the type the caller asked for.
        internal static TOut? Returned<TIn, TOut>(ICommandBuilder commandBuilder, object? result)
        {
            if (ResultHandler(commandBuilder.DatabaseFormatter, typeof(TIn), typeof(TOut)) is { } handler)
                return result is null or DBNull ? default : (TOut?)handler.FromStoredValue(result);

            //Converted rather than unboxed: a server hands the identity back as whatever its own
            //type is (MySQL: ulong), which does not unbox to the int the caller asked for.
            return IdentityConversion.To<TOut>(result);
        }

        //The handler that turns what an insert returned into the type asked for: the identity's own
        //when the caller asks for its property's type, else the one of a type of the caller's own. A
        //handler of a built-in type says nothing about the raw identity of another property.
        private static TypeHandler? ResultHandler(IDatabaseFormatter formatter, Type entity, Type result)
        {
            var handlers = formatter.TypeHandlers;
            if (handlers is null && (formatter as RelationalCommandBuilder)?.CustomTypeMapper is null)
                return null;

            var type = Nullable.GetUnderlyingType(result) ?? result;
            var identity = KeyRules.ReadBackKey(TableDescriptorFactory.Create(entity, formatter), formatter);
            if (identity?.TypeHandler is { } own && own.ClrType == type)
                return own;

            return BuiltInTypes.Contains(type) ? null : handlers?.Find(type);
        }

        public static async Task<object?> Insert<TIn>(this DbConnection connection, TIn item, CancellationToken cancellationToken, DbTransaction? transaction = null)
            => await Insert<TIn>(await Opened(connection, transaction, cancellationToken), null, item, cancellationToken);

        internal static async Task<object?> Insert<TIn>(OperationContext context, ViewStatements? view, TIn item, CancellationToken cancellationToken)
        {
            await context.Prepare(cancellationToken);

            var commandBuilder = context.CommandBuilder;
            var statement = view?.For(commandBuilder).Insert ?? commandBuilder.GetInsertStatement(typeof(TIn));

            //Every generated key, replacing a value set before.
            GenerateKeys(item, statement.TableDescriptor.Keys);

            await using var cmd = context.CreateCommand(statement.Text);
            cmd.CreateParameters(item, statement.TableDescriptor, commandBuilder);
            var result = await cmd.ExecuteScalarAsync(cancellationToken);

            context.Trace($"{statement.Text} --> '{result}'");

            //Write the identity the server picked back onto the entity (it was left at 0), so a
            //caller that holds the entity, IDatabase.Insert included, sees its key. The raw result
            //is still returned as is. BulkInsert reads no identities back.
            if (result is not null and not DBNull)
            {
                var identity = KeyRules.ReadBackKey(statement.TableDescriptor, commandBuilder.DatabaseFormatter);
                if (identity is not null && item is not null && identity.Property.CanWrite)
                    identity.Property.SetValue(item, identity.TypeHandler is { } handler
                        ? handler.FromStoredValue(result)
                        : IdentityConversion.To(result, identity.Property.PropertyType));
            }

            return result;
        }

        public static Task BulkInsert<TIn>(this DbConnection connection, IEnumerable<TIn> items)
            => BulkInsert(connection, items, CancellationToken.None, null);

        public static async Task BulkInsert<TIn>(this DbConnection connection, IEnumerable<TIn> items, CancellationToken cancellationToken, DbTransaction? transaction = null)
            => await BulkInsert<TIn>(await Opened(connection, transaction, cancellationToken), null, items, cancellationToken);

        internal static async Task BulkInsert<TIn>(OperationContext context, ViewStatements? view, IEnumerable<TIn> items, CancellationToken cancellationToken)
        {
            await context.Prepare(cancellationToken);
            //Before anything is read from the source: a builder handed a collection would read it all.
            BulkWriteGuard.ThrowIfWriting(context.Connection);

            var commandBuilder = context.CommandBuilder;

            var statements = view?.For(commandBuilder);
            var tableDescriptor = statements?.Descriptor ?? TableDescriptorFactory.Create(typeof(TIn), commandBuilder.DatabaseFormatter);

            //Every generated key, once per row.
            var generatedKeys = tableDescriptor.Keys.Where(k => k.KeySource == Keys.KeySource.Generator).ToList();

            //The source is read once: a lazy sequence (a Select with no ToList) would yield fresh
            //items on a second pass, without the keys that were just generated.
            if (RelationalCommandBuilder.BulkInsertingAsHere<TIn>(commandBuilder) is { } relational)
            {
                //No item is kept: each gets its keys as the provider reads it.
                var keyed = generatedKeys.Count == 0 ? items : items.Select(item =>
                {
                    GenerateKeys(item, generatedKeys);
                    return item;
                });

                await relational.BulkInsertInto(context.Connection, tableDescriptor, keyed, context.Options, context.Transaction, cancellationToken);
                return;
            }

            //A builder of another kind is handed the items, keys generated, as a collection.
            var materialised = items as IReadOnlyCollection<TIn> ?? items.ToList();
            foreach (var item in materialised)
                GenerateKeys(item, generatedKeys);

            if (statements is null)
                await commandBuilder.BulkInsert(context.Connection, materialised, cancellationToken, context.Transaction);
            else
                await statements.BulkInsert(context.Connection, materialised, context.Transaction, cancellationToken);
        }

        public static async Task Update<TIn>(this DbConnection connection, TIn item)
            => await Update(connection, item, CancellationToken.None);

        public static async Task<object?> Update<TIn>(this DbConnection connection, TIn item, CancellationToken cancellationToken, DbTransaction? transaction = null)
            => await Update<TIn>(await Opened(connection, transaction, cancellationToken), null, item, cancellationToken);

        internal static async Task<object?> Update<TIn>(OperationContext context, ViewStatements? view, TIn item, CancellationToken cancellationToken)
        {
            await context.Prepare(cancellationToken);

            var commandBuilder = context.CommandBuilder;
            var statement = view?.For(commandBuilder).Update ?? commandBuilder.GetUpdateStatement(typeof(TIn));

            await using var cmd = context.CreateCommand(statement.Text);
            cmd.CreateParameters(item, statement.TableDescriptor, commandBuilder);
            var result = await cmd.ExecuteNonQueryAsync(cancellationToken);

            context.Trace($"{statement.Text} --> '{result}'");

            return result;
        }

        public static async Task UpdateColumn<TIn, TValue>(this DbConnection connection, TIn item, string columnName, TValue? value)
            => await UpdateColumn(connection, item, columnName, value, CancellationToken.None);

        public static async Task UpdateColumn<TIn, TValue>(this DbConnection connection, TIn item, string columnName, TValue? value, CancellationToken cancellationToken, DbTransaction? transaction = null)
            => await UpdateColumn<TIn, TValue>(await Opened(connection, transaction, cancellationToken), null, item, columnName, value, cancellationToken);

        internal static async Task UpdateColumn<TIn, TValue>(OperationContext context, ViewStatements? view, TIn item, string columnName, TValue? value, CancellationToken cancellationToken)
        {
            await context.Prepare(cancellationToken);

            var commandBuilder = context.CommandBuilder;
            var statement = view?.For(commandBuilder).UpdateColumn(columnName) ?? commandBuilder.GetUpdateColumnStatement(typeof(TIn), columnName);

            await using var cmd = context.CreateCommand(statement.Text);
            cmd.CreateParameters(item, statement.TableDescriptor, columnName, value, commandBuilder);
            var result = await cmd.ExecuteNonQueryAsync(cancellationToken);

            context.Trace($"{statement.Text} --> '{result}'");
        }

        public static async Task Delete<TIn>(this DbConnection connection, TIn item)
           => await Delete(connection, item, CancellationToken.None);

        public static async Task<object?> Delete<TIn>(this DbConnection connection, TIn item, CancellationToken cancellationToken, DbTransaction? transaction = null)
            => await Delete<TIn>(await Opened(connection, transaction, cancellationToken), null, item, cancellationToken);

        internal static async Task<object?> Delete<TIn>(OperationContext context, ViewStatements? view, TIn item, CancellationToken cancellationToken)
        {
            await context.Prepare(cancellationToken);

            var commandBuilder = context.CommandBuilder;
            var statement = view?.For(commandBuilder).Delete ?? commandBuilder.GetDeleteStatement(typeof(TIn));

            await using var cmd = context.CreateCommand(statement.Text);
            cmd.CreateKeyParameters(item, statement.TableDescriptor, commandBuilder);
            var result = await cmd.ExecuteNonQueryAsync(cancellationToken);

            context.Trace($"{statement.Text} --> '{result}'");

            return result;
        }

        public static async Task DeleteKey<TIn>(this DbConnection connection, object key)
           => await DeleteKey<TIn>(connection, key, CancellationToken.None);

        public static async Task<object?> DeleteKey<TIn>(this DbConnection connection, object key, CancellationToken cancellationToken, DbTransaction? transaction = null)
            => await DeleteKey<TIn>(await Opened(connection, transaction, cancellationToken), null, key, cancellationToken);

        internal static async Task<object?> DeleteKey<TIn>(OperationContext context, ViewStatements? view, object key, CancellationToken cancellationToken)
        {
            await context.Prepare(cancellationToken);

            var commandBuilder = context.CommandBuilder;
            var statement = view?.For(commandBuilder).Delete ?? commandBuilder.GetDeleteStatement(typeof(TIn));

            await using var cmd = context.CreateCommand(statement.Text);
            cmd.CreateKeyParameter<TIn>(key, statement.TableDescriptor, commandBuilder);
            var result = await cmd.ExecuteNonQueryAsync(cancellationToken);

            context.Trace($"{statement.Text} --> '{result}'");

            return result;
        }

        public static async Task<int> Execute(this DbConnection connection, string sql, object? param = null)
            => await Execute(connection, sql, param, CancellationToken.None);

        public static async Task<int> Execute(this DbConnection connection, string sql, object? param, CancellationToken cancellationToken, DbTransaction? transaction = null)
            => await Execute(await Opened(connection, transaction, cancellationToken), sql, param, cancellationToken);

        internal static async Task<int> Execute(OperationContext context, string sql, object? param, CancellationToken cancellationToken)
        {
            await context.Prepare(cancellationToken);

            var commandBuilder = context.CommandBuilder;

            await using var cmd = context.CreateCommand(sql);
            if (param is not null)
                cmd.CreateObjectParameters(param, false, commandBuilder);
            var result = await cmd.ExecuteNonQueryAsync(cancellationToken);
            return result;
        }

        #endregion Commands

        #region Query

        public static string BuildSelectStatement<T>(this DbConnection connection, string? sqlStatement = null)
            => BuildSelectStatement<T>(CommandBuilderFactory.GetCommandBuilder(connection), sqlStatement);

        internal static string BuildSelectStatement<T>(ICommandBuilder commandBuilder, string? sqlStatement)
        {
            var statement = commandBuilder.GetQueryStatement(typeof(T));
            if (sqlStatement is null)
                return statement.Text;

            return statement.Text + " " + sqlStatement;
        }

        public static async Task<List<T>> Query<T>(this DbConnection connection, object? param = null)
            => await Query<T>(connection, param, CancellationToken.None);

        //The command builder is read before the connection is opened, as it always was here.
        public static async Task<List<T>> Query<T>(this DbConnection connection, object? param, CancellationToken cancellationToken, DbTransaction? transaction = null)
            => await Query<T>(OperationContext.Of(connection, transaction), param, cancellationToken);

        internal static async Task<List<T>> Query<T>(OperationContext context, object? param, CancellationToken cancellationToken)
        {
            var commandBuilder = context.CommandBuilder;
            var statement = param is null ? commandBuilder.GetQueryStatement(typeof(T)) : commandBuilder.GetQueryStatement(typeof(T), param.GetType());
            return await ReadRows<T>(context, statement.Text, param, true, cancellationToken);
        }

        public static async Task<List<T>> Query<T>(this DbConnection connection, string sql, object? param = null)
            => await Query<T>(connection, sql, param, CancellationToken.None);

        public static async Task<List<T>> Query<T>(this DbConnection connection, string sql, object? param, CancellationToken cancellationToken, DbTransaction? transaction = null)
            => await ReadRows<T>(await Opened(connection, transaction, cancellationToken), sql, param, false, cancellationToken);

        //isFilter: the statement is the library's, written from the properties of param.
        internal static async Task<List<T>> ReadRows<T>(OperationContext context, string sql, object? param, bool isFilter, CancellationToken cancellationToken)
        {
            await context.Prepare(cancellationToken);

            var commandBuilder = context.CommandBuilder;
            var tableDescriptor = TableDescriptorFactory.Create(typeof(T), commandBuilder.DatabaseFormatter);

            await using var cmd = context.CreateCommand(sql);
            if (param is not null)
                cmd.CreateObjectParameters(param, isFilter, commandBuilder);
            await using var reader = await cmd.ExecuteReaderAsync(ReadBehavior, cancellationToken);

            var results = await reader.Read<T>(tableDescriptor);
            return results;
        }

        /// <summary>
        ///     <see cref="Query{T}(DbConnection, object?)"/>, but the rows are handed over one at a
        ///     time while the reader is still reading, instead of being collected into a list first.
        ///     Memory stays flat whatever the size of the result, and the first rows arrive before
        ///     the query is done.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///     The command and the data reader stay open for as long as the enumeration does, and are
        ///     disposed with it: when it reaches the end, when the caller leaves the loop early
        ///     (<c>break</c>, <c>return</c>, an exception), or when it is cancelled. Always enumerate
        ///     to the end or dispose the enumerator; an abandoned enumerator keeps the reader open.
        ///     </para>
        ///     <para>
        ///     A reader is open on <paramref name="connection"/> meanwhile. A connection runs one
        ///     reader at a time (unless the provider offers multiple active result sets and the
        ///     connection string turns them on), so do not run another command on it from inside the
        ///     loop. The connection itself is the caller's: it is opened if it was closed, as every
        ///     <c>DbConnection</c> extension does, and never closed here.
        ///     </para>
        ///     <para>
        ///     Nothing runs until the first row is requested. A column the type maps and the result
        ///     lacks fails on that first request, as with <see cref="Query{T}(DbConnection, object?)"/>,
        ///     except on an empty result, which never looks at the columns.
        ///     </para>
        /// </remarks>
        public static IAsyncEnumerable<T> QueryStream<T>(this DbConnection connection, object? param = null)
            => QueryStream<T>(connection, param, CancellationToken.None);

        /// <inheritdoc cref="QueryStream{T}(DbConnection, object?)"/>
        public static IAsyncEnumerable<T> QueryStream<T>(this DbConnection connection, object? param, CancellationToken cancellationToken, DbTransaction? transaction = null)
            => QueryStream<T>(OperationContext.Of(connection, transaction), param, cancellationToken);

        internal static IAsyncEnumerable<T> QueryStream<T>(OperationContext context, object? param, CancellationToken cancellationToken)
        {
            var commandBuilder = context.CommandBuilder;
            var statement = param is null ? commandBuilder.GetQueryStatement(typeof(T)) : commandBuilder.GetQueryStatement(typeof(T), param.GetType());
            return StreamRows<T>(context, statement.Text, param, true, cancellationToken);
        }

        /// <inheritdoc cref="QueryStream{T}(DbConnection, object?)"/>
        public static IAsyncEnumerable<T> QueryStream<T>(this DbConnection connection, string sql, object? param = null)
            => QueryStream<T>(connection, sql, param, CancellationToken.None);

        /// <inheritdoc cref="QueryStream{T}(DbConnection, object?)"/>
        public static IAsyncEnumerable<T> QueryStream<T>(this DbConnection connection, string sql, object? param, CancellationToken cancellationToken, DbTransaction? transaction = null)
            => StreamRows<T>(connection, sql, param, transaction, cancellationToken);

        //Raw SQL on a connection the caller passed. Nothing runs until the first row is requested,
        //reading the connection's configuration included.
        private static async IAsyncEnumerable<T> StreamRows<T>(DbConnection connection, string sql, object? param, DbTransaction? transaction, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await foreach (var row in StreamRows<T>(await Opened(connection, transaction, cancellationToken), sql, param, false, cancellationToken))
                yield return row;
        }

        //isFilter: as in ReadRows.
        internal static async IAsyncEnumerable<T> StreamRows<T>(OperationContext context, string sql, object? param, bool isFilter, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await context.Prepare(cancellationToken);

            var commandBuilder = context.CommandBuilder;
            var tableDescriptor = TableDescriptorFactory.Create(typeof(T), commandBuilder.DatabaseFormatter);

            //Disposed in reverse order when the enumeration ends, however it ends.
            await using var cmd = context.CreateCommand(sql);
            if (param is not null)
                cmd.CreateObjectParameters(param, isFilter, commandBuilder);

            //Default access, not SequentialAccess: a row reader resolves each column's ordinal by name,
            //reads the columns in the order of the type (not of the result set), and checks IsDBNull
            //before reading a value, so a column is touched twice. A sequential reader allows none of
            //that: it only moves forward through the columns, once each.
            await using var reader = await cmd.ExecuteReaderAsync(ReadBehavior, cancellationToken);

            if (!reader.HasRows)
            {
                context.Trace($"{sql} --> 0 rows streamed");
                yield break;
            }

            var rowReader = DbReaderExtensions.GetRowReader<T>(tableDescriptor);
            var ordinals = rowReader.GetOrdinals(reader);

            var count = 0;
            var completed = false;
            try
            {
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!await reader.ReadAsync(cancellationToken))
                        break;

                    ++count;
                    yield return rowReader.Read(reader, ordinals);
                }

                completed = true;
            }
            finally
            {
                //Disposing a reader reads what is left of the result to move past it, which for an
                //enumeration left early on a big result is the very cost streaming is meant to
                //avoid. Cancelling the command first makes the server stop sending.
                if (!completed)
                    CancelQuietly(cmd);

                context.Trace($"{sql} --> {count} rows streamed{(completed ? string.Empty : ", stopped early")}");
            }
        }

        public static async Task<T?> QuerySingle<T>(this DbConnection connection, string sql, object? param = null)
            => await QuerySingle<T>(connection, sql, param, CancellationToken.None);

        public static async Task<T?> QuerySingle<T>(this DbConnection connection, string sql, object? param, CancellationToken cancellationToken, DbTransaction? transaction = null)
            => await ReadRow<T>(await Opened(connection, transaction, cancellationToken), sql, param, cancellationToken);

        //Raw SQL read as one row.
        internal static async Task<T?> ReadRow<T>(OperationContext context, string sql, object? param, CancellationToken cancellationToken)
        {
            await context.Prepare(cancellationToken);

            var commandBuilder = context.CommandBuilder;
            var tableDescriptor = TableDescriptorFactory.Create(typeof(T), commandBuilder.DatabaseFormatter);

            await using var cmd = context.CreateCommand(sql);
            if (param is not null)
                cmd.CreateObjectParameters(param, false, commandBuilder);
            await using var reader = await cmd.ExecuteReaderAsync(ReadSingleBehavior, cancellationToken);

            return await reader.ReadSingle<T>(tableDescriptor);
        }

        public static async Task<T?> QuerySingle<T>(this DbConnection connection, object param)
            => await QuerySingle<T>(connection, param, CancellationToken.None);

        public static async Task<T?> QuerySingle<T>(this DbConnection connection, object param, CancellationToken cancellationToken, DbTransaction? transaction = null)
            => await QuerySingle<T>(await Opened(connection, transaction, cancellationToken), null, param, cancellationToken);

        internal static async Task<T?> QuerySingle<T>(OperationContext context, ViewStatements? view, object param, CancellationToken cancellationToken)
        {
            await context.Prepare(cancellationToken);

            var commandBuilder = context.CommandBuilder;
            var statement = view?.For(commandBuilder).SelectBy(param.GetType()) ?? commandBuilder.GetQueryStatement(typeof(T), param.GetType());

            await using var cmd = context.CreateCommand(statement.Text);
            cmd.CreateObjectParameters(param, true, commandBuilder);

            await using var reader = await cmd.ExecuteReaderAsync(ReadSingleBehavior, cancellationToken);

            return await reader.ReadSingle<T>(statement.TableDescriptor);
        }

        public static async Task<T?> QueryKey<T>(this DbConnection connection, object key)
            => await QueryKey<T>(connection, key, CancellationToken.None);

        public static async Task<T?> QueryKey<T>(this DbConnection connection, object key, CancellationToken cancellationToken, DbTransaction? transaction = null)
            => await QueryKey<T>(await Opened(connection, transaction, cancellationToken), null, key, cancellationToken);

        internal static async Task<T?> QueryKey<T>(OperationContext context, ViewStatements? view, object key, CancellationToken cancellationToken)
        {
            await context.Prepare(cancellationToken);

            var commandBuilder = context.CommandBuilder;
            var statement = view?.For(commandBuilder).SelectByKey ?? commandBuilder.GetQueryByKeyStatement(typeof(T));

            await using var cmd = context.CreateCommand(statement.Text);
            cmd.CreateKeyParameter<T>(key, statement.TableDescriptor, commandBuilder);
            await using var reader = await cmd.ExecuteReaderAsync(ReadSingleBehavior, cancellationToken);

            return await reader.ReadSingle<T>(statement.TableDescriptor);
        }

        public static async Task<List<T>> QueryKeys<T>(this DbConnection connection, IEnumerable<object> keys)
            => await QueryKeys<T>(connection, keys, CancellationToken.None);

        public static async Task<List<T>> QueryKeys<T>(this DbConnection connection, IEnumerable<object> keys, CancellationToken cancellationToken, DbTransaction? transaction = null)
            => await QueryKeys<T>(await Opened(connection, transaction, cancellationToken), null, keys, cancellationToken);

        internal static async Task<List<T>> QueryKeys<T>(OperationContext context, ViewStatements? view, IEnumerable<object> keys, CancellationToken cancellationToken)
        {
            await context.Prepare(cancellationToken);

            var commandBuilder = context.CommandBuilder;

            var results = new List<T>();
            foreach (var statement in QueryKeyBatches.Build(commandBuilder, typeof(T), keys, view?.For(commandBuilder)))
            {
                await using var cmd = context.CreateCommand(statement.Text);
                cmd.CreateStatementParameters(statement, commandBuilder);

                await using var reader = await cmd.ExecuteReaderAsync(ReadBehavior, cancellationToken);

                results.AddRange(await reader.Read<T>(statement.TableDescriptor));
            }

            return results;
        }

        #endregion

        #region Private

        internal static async Task EnsureConnectionOpen(DbConnection connection, CancellationToken cancellationToken)
        {
            if (connection.State != ConnectionState.Open)
                await connection.OpenAsync(cancellationToken);
        }

        //The context of a connection the caller passed to an extension, read once the connection is
        //open and inside the returned task, as the extensions always did: a connection no command
        //builder supports is still opened, and fails in the task rather than at the call.
        private static async Task<OperationContext> Opened(DbConnection connection, DbTransaction? transaction, CancellationToken cancellationToken)
        {
            await EnsureConnectionOpen(connection, cancellationToken);
            return OperationContext.Of(connection, transaction);
        }

        /// <summary>
        ///     Asks the provider to stop a running command. Best effort: the enumeration is already
        ///     ending, and a provider that cannot cancel (or has nothing left to cancel) must not
        ///     replace the caller's own outcome with an exception of its own.
        /// </summary>
        private static void CancelQuietly(DbCommand command)
        {
            try
            {
                command.Cancel();
            }
            catch (Exception)
            {
                //Nothing to do: the reader is disposed right after, which is what releases it.
            }
        }

        /// <summary>
        ///     The one place a parameter is bound. Every parameter the library creates comes through
        ///     here, so the provider's <see cref="ICommandBuilder.PrepareParameter"/> sees all of them
        ///     and none can slip past it.
        /// </summary>
        private static void Bind(DbCommand command, ICommandBuilder commandBuilder, string name, ColumnDescriptor? column, object? value, DbType? dbType = null, Type? valueType = null, bool converted = false)
        {
            //The one place a handled value is converted, before anything declares the parameter from
            //it. Whatever is not an instance of the handler's type passes through: a null, which never
            //reaches a handler, and a value already of the stored type. A value that was converted
            //already (a hole of Sql(...), whose handler is called when the statement is rendered, before
            //a connection is opened) is not converted again, which a handler of a type to itself would do.
            if (!converted && column?.TypeHandler is { } handler && handler.ClrType.IsInstanceOfType(value))
                value = handler.ToStoredValue(value!);

            var parameter = ParameterDeclaration.Bind(command, name, column, value, dbType, valueType);
            commandBuilder.PrepareParameter(parameter, column);
            //After the provider's own, so that a handler has the last word on its columns.
            column?.TypeHandler?.Prepare(parameter, column);
        }

        private static void CreateParameters<T>(this DbCommand command, T t, TableDescriptor tableDescriptor, ICommandBuilder commandBuilder)
        {
            CreateParameters(command, t!, tableDescriptor.Columns, commandBuilder);
        }

        private static void CreateParameters<T, TValue>(this DbCommand command, T t, TableDescriptor tableDescriptor, string columnName, TValue? value, ICommandBuilder commandBuilder)
        {
            //The column the statement sets, found as it finds it: two columns may differ by case alone.
            var column = tableDescriptor.Columns.FirstOrDefault(c => c.Name == columnName && !c.IsKey) ?? throw new ValidationException($"column '{columnName}' doesn't exists");
            CreateParameter(command, column, value, column.ParameterName, commandBuilder);

            //Ensure keys are also added for the where clause
            CreateKeyParameters(command, t!, tableDescriptor, commandBuilder);
        }

        //A filter fills a statement written with the parameter names of its columns. Raw SQL was
        //written by the caller, with the names of the properties. A Sql(...) statement was rendered
        //with the names of its parameters, each bound with the column its hole has (the one a
        //property of the same type has in a parameter object), so that a handler converts and
        //prepares it, and a null is declared from the type of its hole.
        private static void CreateObjectParameters(this DbCommand command, object param, bool isFilter, ICommandBuilder commandBuilder)
        {
            if (param is RenderedSql rendered)
            {
                foreach (var (name, value, column) in rendered.Parameters)
                    Bind(command, commandBuilder, name, column, value, converted: true);
                return;
            }

            var tableDescriptor = TableDescriptorFactory.Create(param.GetType(), commandBuilder.DatabaseFormatter);
            foreach (var column in tableDescriptor.Columns)
                command.CreateParameter(column, column.Property.GetValue(param, null), isFilter ? column.ParameterName : column.ObjectParameterName, commandBuilder);
        }

        private static void CreateKeyParameters<T>(this DbCommand command, T t, TableDescriptor tableDescriptor, ICommandBuilder commandBuilder)
        {
            var columns = tableDescriptor.Columns.Where(c => c.IsKey);
            CreateParameters(command, t!, columns, commandBuilder);
        }

        private static void CreateKeyParameter<T>(this DbCommand command, object key, TableDescriptor tableDescriptor, ICommandBuilder commandBuilder)
        {
            var columns = tableDescriptor.Columns.Where(c => c.IsKey);
            if (columns.Count() != 1)
                throw new DatabaseException($"{tableDescriptor.Name} : Must have exactly one key, found {columns.Count()}");

            var column = columns.First();

            Bind(command, commandBuilder, column.ParameterName, column, key);
        }

        /// <summary>
        ///     Binds the values the statement carries beside its text. Used by statements whose
        ///     parameters do not derive from the columns of a type — the list of an <c>IN</c>,
        ///     whose length is only known at the call.
        /// </summary>
        private static void CreateStatementParameters(this DbCommand command, TextStatement statement, ICommandBuilder commandBuilder)
        {
            foreach (var statementParameter in statement.Parameters)
                Bind(command, commandBuilder, statementParameter.Name, statementParameter.Column, statementParameter.Value);
        }

        private static void CreateParameters(this DbCommand command, object t, IEnumerable<ColumnDescriptor> columns, ICommandBuilder commandBuilder)
        {
            foreach (var column in columns)
                command.CreateParameter(t, column, commandBuilder);
        }

        private static void CreateParameter(this DbCommand command, object t, ColumnDescriptor column, ICommandBuilder commandBuilder)
        {
            var value = column.Property.GetValue(t, null);
            command.CreateParameter(column, value, column.ParameterName, commandBuilder);
        }

        private static void CreateParameter(this DbCommand command, ColumnDescriptor column, object? value, string name, ICommandBuilder commandBuilder)
        {
            if (column.Json)
                Bind(command, commandBuilder, name, column, ToJsonString(value), DbType.String);
            else if (value is null && column.Property.PropertyType == Types.TypeDateTimeOffset && string.IsNullOrEmpty(column.Default))
                Bind(command, commandBuilder, name, column, DateTimeOffset.UtcNow);
            else
                Bind(command, commandBuilder, name, column, value);
        }

        private static void GenerateKeys<TIn>(TIn item, IEnumerable<ColumnDescriptor> keys)
        {
            foreach (var key in keys)
            {
                if (key.KeySource != Keys.KeySource.Generator)
                    continue;

                key.Property.SetValue(item, ToPropertyValue(key, NewGeneratedKey(key)));
            }
        }

        //A value from the key's generator. A generator that returns null is refused here, by name:
        //further on the value would only fail as a bare NullReferenceException.
        private static object NewGeneratedKey(ColumnDescriptor key)
        {
            var generator = key.KeyGenerator!;
            return generator.NewKey(key)
                ?? throw new DatabaseException($"The key generator '{generator.GetType().Name}' returned null for the key {key.Property.ReflectedType!.Name}.{key.Property.Name}: a key generator must return a value.");
        }

        //A generated value of the property's type is set as it is. One of the type the property's
        //handler stores goes through the handler; any other is handed over as it is, and SetValue
        //refuses it, as it does for any property it does not fit.
        private static object ToPropertyValue(ColumnDescriptor key, object generated)
        {
            var type = Nullable.GetUnderlyingType(key.Property.PropertyType) ?? key.Property.PropertyType;
            if (generated.GetType() != type && key.TypeHandler is { } handler && handler.StoredType == generated.GetType())
                return handler.FromStoredValue(generated)!;

            return generated;
        }

        #endregion
    }
}
