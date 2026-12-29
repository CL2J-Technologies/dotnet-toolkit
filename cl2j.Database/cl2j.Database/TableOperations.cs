using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Runtime.CompilerServices;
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
    /// <summary>
    ///     The operations on a table and the raw statements, written once for a database, its table
    ///     views and its sessions, with the binding of their parameters.
    /// </summary>
    internal static class TableOperations
    {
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

        #region DDL

        //The operations are written once, for the database, the sessions and the table views, and
        //take what they run with from their caller (OperationContext): its connection, transaction
        //and command builder. A view passes its statements, the database none.
        internal static async Task<bool> TableExists(OperationContext context, ViewStatements view, CancellationToken cancellationToken)
        {
            await context.Prepare(cancellationToken);

            var commandBuilder = context.CommandBuilder;
            var statement = view.For(commandBuilder).TableExists;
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

        internal static async Task CreateTable(OperationContext context, ViewStatements view, CancellationToken cancellationToken)
        {
            await context.Prepare(cancellationToken);

            var commandBuilder = context.CommandBuilder;
            var statement = view.For(commandBuilder).CreateTable;
            context.Trace(statement.Text);

            await using var cmd = context.CreateCommand(statement.Text);
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }

        internal static async Task DropTable(OperationContext context, ViewStatements view, CancellationToken cancellationToken)
        {
            await context.Prepare(cancellationToken);

            var commandBuilder = context.CommandBuilder;
            var statement = view.For(commandBuilder).DropTable;
            context.Trace(statement.Text);

            //No catch either. An empty one made a failed drop indistinguishable from a successful
            //one, so a table that could not be dropped — held by another session, or not there at
            //all — reported success. DropTableIfExists is where "only if it is there" belongs.
            await using var cmd = context.CreateCommand(statement.Text);
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }

        #endregion DDL

        #region Commands

        internal static async Task<string> NewKey<T>(OperationContext context, CancellationToken cancellationToken)
        {
            await context.Prepare(cancellationToken);

            var tableDescriptor = TableDescriptorFactory.Create(typeof(T), context.CommandBuilder.DatabaseFormatter);

            //A key the caller supplies and has a generator for (the way the caller gets a value to
            //set) comes before a generated one.
            var key = tableDescriptor.Keys.FirstOrDefault(k => k.KeyGenerator is not null && k.KeySource == Keys.KeySource.Caller)
                ?? tableDescriptor.Keys.FirstOrDefault(k => k.KeyGenerator is not null)
                ?? throw new DatabaseException($"'{typeof(T).Name}' has no key with a key generator");

            if (key.KeyGenerator!.KeyType != Types.TypeString)
                throw new InvalidOperationException($"The key {typeof(T).Name}.{key.Property.Name} is made as a '{key.KeyGenerator.KeyType.Name}', not a string: use IDatabaseTable<T>.NewKey<TKey>.");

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

        internal static async Task<object?> Insert<TIn>(OperationContext context, ViewStatements view, TIn item, CancellationToken cancellationToken)
        {
            await context.Prepare(cancellationToken);

            var commandBuilder = context.CommandBuilder;
            var statement = view.For(commandBuilder).Insert;

            //Every generated key, replacing a value set before.
            GenerateKeys(item, statement.TableDescriptor.Keys);

            await using var cmd = context.CreateCommand(statement.Text);
            cmd.CreateParameters(item, statement.TableDescriptor, commandBuilder);
            var result = await cmd.ExecuteScalarAsync(cancellationToken);

            context.Trace($"{statement.Text} --> '{result}'");

            //Write the identity the server picked back onto the entity (it was left at 0), so a
            //caller that holds the entity sees its key. The raw result is still returned as is.
            //BulkInsert reads no identities back.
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

        #region Upsert

        //Read before a connection is opened: a value that is not there compares with nothing.
        internal static void RefuseNullMatch<TIn>(UpsertDescriptor upsert, TIn item)
        {
            foreach (var column in upsert.Match)
            {
                //A key from a generator is filled before it is bound.
                if (column.KeySource == Keys.KeySource.Generator)
                    continue;

                var value = column.Property.GetValue(item);
                if (value is not null && column.TypeHandler is { } handler && handler.ClrType.IsInstanceOfType(value))
                    value = handler.ToStoredValue(value);

                if (value is null or DBNull)
                    throw new ArgumentException($"{column.Property.ReflectedType!.Name}.{column.Property.Name} is null: a value of the match is compared with its column, and null matches no row.", nameof(item));
            }
        }

        internal static async Task<bool> Upsert<TIn>(OperationContext context, UpsertDescriptor upsert, TextStatement statement, TIn item, bool ambient, CancellationToken cancellationToken)
        {
            await context.Prepare(cancellationToken);
            GenerateUpsertKeys(item, upsert);

            //The item takes the keys once the whole batch has succeeded.
            var stored = await RunUpsert(context, ambient, async () =>
            {
                await using var cmd = context.CreateCommand(statement.Text);
                CreateUpsertParameters(cmd, item, upsert, context.CommandBuilder);

                (DbRowReader<TIn> Reader, TIn Row)? read = null;
                try
                {
                    await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                    if (!upsert.MatchesKey && await reader.ReadAsync(cancellationToken))
                    {
                        var keys = KeyReader<TIn>(upsert);
                        read = (keys, keys.Read(reader, keys.GetOrdinals(reader)));
                    }

                    await ReadToEnd(reader, cancellationToken);
                }
                catch (DbException error) when (UpsertFailure(context.CommandBuilder, error, upsert) is { } failure)
                {
                    throw failure;
                }

                return read;
            }, cancellationToken);

            context.Trace(statement.Text);

            if (stored is { } found)
                foreach (var key in upsert.Table.Keys)
                    if (key.Property.CanWrite)
                        key.Property.SetValue(item, key.Property.GetValue(found.Row));

            return true;
        }

        internal static async Task<bool> InsertIfNotExists<TIn>(OperationContext context, UpsertDescriptor upsert, TextStatement statement, TIn item, bool ambient, CancellationToken cancellationToken)
        {
            await context.Prepare(cancellationToken);
            var commandBuilder = context.CommandBuilder;
            var replaced = GenerateUpsertKeys(item, upsert);

            //One row when the item was added: its identity, or 1 where there is none.
            var (added, result) = await RunUpsert(context, ambient, async () =>
            {
                await using var cmd = context.CreateCommand(statement.Text);
                CreateUpsertParameters(cmd, item, upsert, commandBuilder);
                bool one;
                object? value;

                try
                {
                    await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                    one = await reader.ReadAsync(cancellationToken);
                    value = one ? reader.GetValue(0) : null;

                    await ReadToEnd(reader, cancellationToken);
                }
                catch (DbException error) when (UpsertFailure(commandBuilder, error, upsert) is { } failure)
                {
                    throw failure;
                }

                return (one, value);
            }, cancellationToken);

            context.Trace($"{statement.Text} --> '{result}'");

            if (!added)
            {
                //Nothing was written: the item keeps the keys it came with.
                foreach (var (key, value) in replaced)
                    key.Property.SetValue(item, value);
                return false;
            }

            var identity = KeyRules.ReadBackKey(upsert.Table, commandBuilder.DatabaseFormatter);
            if (identity is not null && identity.Property.CanWrite)
                identity.Property.SetValue(item, identity.TypeHandler is { } handler
                    ? handler.FromStoredValue(result!)
                    : IdentityConversion.To(result, identity.Property.PropertyType));

            return true;
        }

        //The runs of one call: a deadlock between calls at the same time is rare, and rarer again at
        //each run.
        private const int MaxRuns = 5;

        //What a server answers in a transaction an error has aborted: PostgreSQL's in_failed_sql_transaction.
        private const string AbortedTransaction = "25P02";

        //Runs a call again when the server ended it, having written nothing: see RunAgainAfter. Never
        //in an ambient transaction, which the caller looks for before anything is awaited.
        private static async Task<TResult> RunUpsert<TResult>(OperationContext context, bool ambient, Func<Task<TResult>> run, CancellationToken cancellationToken)
        {
            DbException? ended = null;
            var duplicated = false;
            for (var runs = 1; ; runs++)
            {
                try
                {
                    return await run();
                }
                //The call was in a transaction begun by hand: the error that ended it is the one to report.
                catch (DbException error) when (ended is not null && error.SqlState == AbortedTransaction)
                {
                    return await Task.FromException<TResult>(ended);
                }
                catch (DbException error) when (runs < MaxRuns && !ambient && context.CanRunAgain && !cancellationToken.IsCancellationRequested
                    && context.CommandBuilder is RelationalCommandBuilder relational
                    && relational.RunAgainAfter(error) is var again && (again == RunAgain.Again || (again == RunAgain.Once && !duplicated)))
                {
                    ended = error;
                    duplicated |= again == RunAgain.Once;
                    context.Trace($"Run {runs} of an upsert failed, and it is run again: {error.Message}");
                }
            }
        }

        //An error of a later statement of the batch is only raised once its result is reached.
        private static async Task ReadToEnd(DbDataReader reader, CancellationToken cancellationToken)
        {
            while (await reader.NextResultAsync(cancellationToken))
            {
            }
        }

        private static DatabaseException? UpsertFailure(ICommandBuilder commandBuilder, DbException error, UpsertDescriptor upsert)
            => (commandBuilder as RelationalCommandBuilder)?.UpsertFailure(error, upsert.Table);

        //The key columns alone, read as a query reads them.
        private static DbRowReader<TIn> KeyReader<TIn>(UpsertDescriptor upsert)
            => (DbRowReader<TIn>)(upsert.KeyReader ??= RuntimeRowReader.Create<TIn>(new TableDescriptor { Columns = upsert.Table.Keys }));

        //A generated key that is part of the match says which row is meant: it is made only when the
        //item holds none. Any other is made for the insert, as Insert does. Returns what was replaced.
        private static List<(ColumnDescriptor Key, object? Value)> GenerateUpsertKeys<TIn>(TIn item, UpsertDescriptor upsert)
        {
            var replaced = new List<(ColumnDescriptor Key, object? Value)>();
            foreach (var key in upsert.Table.Keys)
            {
                if (key.KeySource != Keys.KeySource.Generator)
                    continue;

                var value = key.Property.GetValue(item);
                if (upsert.Match.Contains(key) && !IsUnset(value))
                    continue;

                replaced.Add((key, value));
                key.Property.SetValue(item, ToPropertyValue(key, NewGeneratedKey(key)));
            }

            return replaced;
        }

        private static bool IsUnset(object? value)
            => value switch
            {
                null => true,
                string text => text.Length == 0,
                ValueType number => number.Equals(Activator.CreateInstance(number.GetType())),
                _ => false,
            };

        private static void CreateUpsertParameters<TIn>(DbCommand command, TIn item, UpsertDescriptor upsert, ICommandBuilder commandBuilder)
        {
            foreach (var column in upsert.Insert)
                command.CreateParameter(item!, column, commandBuilder);

            foreach (var column in upsert.Match)
            {
                var name = UpsertDescriptor.SearchParameterName(column);
                //Beside a value parameter that can lose characters, this one compares them all.
                if (ParameterTyping.LosesCharacters(column))
                    Bind(command, commandBuilder, name, column, column.Property.GetValue(item), DbType.String);
                //A match other than the key is also compared as a filter is.
                else if (!upsert.MatchesKey)
                    BindFiltered(command, commandBuilder, name, column, column.Property.GetValue(item));
            }
        }

        #endregion

        internal static async Task BulkInsert<TIn>(OperationContext context, ViewStatements view, IEnumerable<TIn> items, CancellationToken cancellationToken)
        {
            await context.Prepare(cancellationToken);
            //Before anything is read from the source: a builder handed a collection would read it all.
            BulkWriteGuard.ThrowIfWriting(context.Connection);

            var commandBuilder = context.CommandBuilder;

            var statements = view.For(commandBuilder);
            var tableDescriptor = statements.Descriptor;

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

                await relational.BulkInsertInto(context.Connection, tableDescriptor, keyed, context.Options, context.Transaction, context.OpenedForThisCall, cancellationToken);
                return;
            }

            //A builder of another kind is handed the items, keys generated, as a collection.
            var materialised = items as IReadOnlyCollection<TIn> ?? items.ToList();
            foreach (var item in materialised)
                GenerateKeys(item, generatedKeys);

            await statements.BulkInsert(context.Connection, materialised, context.Options, context.Transaction, cancellationToken);
        }

        internal static async Task<int> Update<TIn>(OperationContext context, ViewStatements view, TIn item, CancellationToken cancellationToken)
        {
            await context.Prepare(cancellationToken);

            var commandBuilder = context.CommandBuilder;
            var statement = view.For(commandBuilder).Update;

            await using var cmd = context.CreateCommand(statement.Text);
            cmd.CreateParameters(item, statement.TableDescriptor, commandBuilder);
            var result = await cmd.ExecuteNonQueryAsync(cancellationToken);

            context.Trace($"{statement.Text} --> '{result}'");

            return result;
        }

        internal static async Task UpdateColumn<TIn, TValue>(OperationContext context, ViewStatements view, TIn item, string columnName, TValue? value, CancellationToken cancellationToken)
        {
            await context.Prepare(cancellationToken);

            var commandBuilder = context.CommandBuilder;
            var statement = view.For(commandBuilder).UpdateColumn(columnName);

            await using var cmd = context.CreateCommand(statement.Text);
            cmd.CreateParameters(item, statement.TableDescriptor, columnName, value, commandBuilder);
            var result = await cmd.ExecuteNonQueryAsync(cancellationToken);

            context.Trace($"{statement.Text} --> '{result}'");
        }

        internal static async Task<int> Delete<TIn>(OperationContext context, ViewStatements view, TIn item, CancellationToken cancellationToken)
        {
            await context.Prepare(cancellationToken);

            var commandBuilder = context.CommandBuilder;
            var statement = view.For(commandBuilder).Delete;

            await using var cmd = context.CreateCommand(statement.Text);
            cmd.CreateKeyParameters(item, statement.TableDescriptor, commandBuilder);
            var result = await cmd.ExecuteNonQueryAsync(cancellationToken);

            context.Trace($"{statement.Text} --> '{result}'");

            return result;
        }

        internal static async Task<int> DeleteKey<TIn>(OperationContext context, ViewStatements view, object key, CancellationToken cancellationToken)
        {
            await context.Prepare(cancellationToken);

            var commandBuilder = context.CommandBuilder;
            var statement = view.For(commandBuilder).Delete;

            await using var cmd = context.CreateCommand(statement.Text);
            cmd.CreateKeyParameter<TIn>(key, statement.TableDescriptor, commandBuilder);
            var result = await cmd.ExecuteNonQueryAsync(cancellationToken);

            context.Trace($"{statement.Text} --> '{result}'");

            return result;
        }

        internal static async Task<int> Execute(OperationContext context, string sql, object? param, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(sql);

            await context.Prepare(cancellationToken);

            var commandBuilder = context.CommandBuilder;

            await using var cmd = context.CreateCommand(sql);
            if (param is not null)
                cmd.CreateObjectParameters(param, null, commandBuilder);
            var result = await cmd.ExecuteNonQueryAsync(cancellationToken);
            return result;
        }

        #endregion Commands

        #region Query

        //filtered: the table the statement is written for, when it is the library's, written from the
        //properties of param; null for raw SQL.
        internal static async Task<List<T>> ReadRows<T>(OperationContext context, string sql, object? param, TableDescriptor? filtered, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(sql);

            await context.Prepare(cancellationToken);

            var commandBuilder = context.CommandBuilder;
            var tableDescriptor = TableDescriptorFactory.Create(typeof(T), commandBuilder.DatabaseFormatter);

            await using var cmd = context.CreateCommand(sql);
            if (param is not null)
                cmd.CreateObjectParameters(param, filtered, commandBuilder);
            await using var reader = await cmd.ExecuteReaderAsync(ReadBehavior, cancellationToken);

            var results = await reader.Read<T>(tableDescriptor);
            return results;
        }

        //filtered: as in ReadRows.
        internal static async IAsyncEnumerable<T> StreamRows<T>(OperationContext context, string sql, object? param, TableDescriptor? filtered, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(sql);

            await context.Prepare(cancellationToken);

            var commandBuilder = context.CommandBuilder;
            var tableDescriptor = TableDescriptorFactory.Create(typeof(T), commandBuilder.DatabaseFormatter);

            //Disposed in reverse order when the enumeration ends, however it ends.
            await using var cmd = context.CreateCommand(sql);
            if (param is not null)
                cmd.CreateObjectParameters(param, filtered, commandBuilder);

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

        //Raw SQL read as one row.
        internal static async Task<T?> ReadRow<T>(OperationContext context, string sql, object? param, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(sql);

            await context.Prepare(cancellationToken);

            var commandBuilder = context.CommandBuilder;
            var tableDescriptor = TableDescriptorFactory.Create(typeof(T), commandBuilder.DatabaseFormatter);

            await using var cmd = context.CreateCommand(sql);
            if (param is not null)
                cmd.CreateObjectParameters(param, null, commandBuilder);
            await using var reader = await cmd.ExecuteReaderAsync(ReadSingleBehavior, cancellationToken);

            return await reader.ReadSingle<T>(tableDescriptor);
        }

        internal static async Task<T?> QuerySingle<T>(OperationContext context, ViewStatements view, object param, CancellationToken cancellationToken)
        {
            await context.Prepare(cancellationToken);

            var commandBuilder = context.CommandBuilder;
            var statement = view.For(commandBuilder).SelectSingleBy(param.GetType());

            await using var cmd = context.CreateCommand(statement.Text);
            cmd.CreateObjectParameters(param, statement.TableDescriptor, commandBuilder);

            await using var reader = await cmd.ExecuteReaderAsync(ReadSingleBehavior, cancellationToken);

            return await reader.ReadSingle<T>(statement.TableDescriptor);
        }

        internal static async Task<T?> QueryKey<T>(OperationContext context, ViewStatements view, object key, CancellationToken cancellationToken)
        {
            await context.Prepare(cancellationToken);

            var commandBuilder = context.CommandBuilder;
            var statement = view.For(commandBuilder).SelectByKey;

            await using var cmd = context.CreateCommand(statement.Text);
            cmd.CreateKeyParameter<T>(key, statement.TableDescriptor, commandBuilder);
            await using var reader = await cmd.ExecuteReaderAsync(ReadSingleBehavior, cancellationToken);

            return await reader.ReadSingle<T>(statement.TableDescriptor);
        }

        internal static async Task<List<T>> QueryKeys<T>(OperationContext context, ViewStatements view, IEnumerable<object> keys, CancellationToken cancellationToken)
        {
            await context.Prepare(cancellationToken);

            var commandBuilder = context.CommandBuilder;

            var results = new List<T>();
            foreach (var statement in QueryKeyBatches.Build(commandBuilder, view.For(commandBuilder), keys))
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
        private static void Bind(DbCommand command, ICommandBuilder commandBuilder, string name, ColumnDescriptor? column, object? value, DbType? dbType = null, Type? valueType = null, bool converted = false, bool filter = false)
        {
            //The one place a handled value is converted, before anything declares the parameter from
            //it. Whatever is not an instance of the handler's type passes through: a null, which never
            //reaches a handler, and a value already of the stored type. A value that was converted
            //already (a hole of Sql(...), whose handler is called when the statement is rendered, before
            //a connection is opened) is not converted again, which a handler of a type to itself would do.
            if (!converted && column?.TypeHandler is { } handler && handler.ClrType.IsInstanceOfType(value))
                value = handler.ToStoredValue(value!);

            var parameter = ParameterDeclaration.Bind(command, name, column, value, dbType, valueType, filter);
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

        //A filter fills a statement written with the parameter names of its columns, and each of its
        //properties is bound as the column of the table it filters on, when it names one: that column
        //knows its type, its length and its handler, which the property of an anonymous object does
        //not. Raw SQL was written by the caller, with the names of the properties. A Sql(...) statement was rendered
        //with the names of its parameters, each bound with the column its hole has (the one a
        //property of the same type has in a parameter object), so that a handler converts and
        //prepares it, and a null is declared from the type of its hole.
        private static void CreateObjectParameters(this DbCommand command, object param, TableDescriptor? filtered, ICommandBuilder commandBuilder)
        {
            if (param is RenderedSql rendered)
            {
                foreach (var (name, value, column) in rendered.Parameters)
                    Bind(command, commandBuilder, name, column, value, converted: true);
                return;
            }

            var tableDescriptor = TableDescriptorFactory.Create(param.GetType(), commandBuilder.DatabaseFormatter);
            foreach (var column in tableDescriptor.Columns)
            {
                var value = column.Property.GetValue(param, null);
                if (filtered is null)
                    command.CreateParameter(column, value, column.ObjectParameterName, commandBuilder);
                else if (filtered.Columns.FirstOrDefault(c => c.Name == column.Name) is { } filteredColumn)
                    BindFiltered(command, commandBuilder, column.ParameterName, filteredColumn, value);
                else
                    command.CreateParameter(column, value, column.ParameterName, commandBuilder);
            }
        }

        //The value of a filter, bound as the column it is compared with. Not as a value to write:
        //nothing here is the default of a column.
        private static void BindFiltered(DbCommand command, ICommandBuilder commandBuilder, string name, ColumnDescriptor column, object? value)
        {
            if (column.Json)
                Bind(command, commandBuilder, name, column, JsonColumnText.ToJsonString(value), DbType.String);
            else
                Bind(command, commandBuilder, name, column, value, filter: true);
        }

        private static void CreateKeyParameters<T>(this DbCommand command, T t, TableDescriptor tableDescriptor, ICommandBuilder commandBuilder)
            => CreateParameters(command, t!, tableDescriptor.KeyColumns, commandBuilder);

        private static void CreateKeyParameter<T>(this DbCommand command, object key, TableDescriptor tableDescriptor, ICommandBuilder commandBuilder)
        {
            var columns = tableDescriptor.KeyColumns;
            if (columns.Length != 1)
                throw new DatabaseException($"{tableDescriptor.Name} : Must have exactly one key, found {columns.Length}");

            var column = columns[0];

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
                Bind(command, commandBuilder, name, column, JsonColumnText.ToJsonString(value), DbType.String);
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
