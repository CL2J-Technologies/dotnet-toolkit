using System.Collections.Concurrent;
using System.Data.Common;
using System.Runtime.CompilerServices;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;
using cl2j.Database.Exceptions;

namespace cl2j.Database.CommandBuilders
{
    /// <summary>
    ///     The statements one view uses, for the command builder that serves its connections. Those of
    ///     the default table of a type are kept per command builder, so every view of that type shares
    ///     them; those of a table named at run time are the view's own.
    /// </summary>
    internal sealed class ViewStatements(Type type, TableName? table)
    {
        //Weak on the builder: a collected builder takes its statements with it.
        private static readonly ConditionalWeakTable<ICommandBuilder, ConcurrentDictionary<Type, TableStatements>> DefaultTables = new();

        private TableStatements? statements;

        public TableStatements For(ICommandBuilder commandBuilder)
        {
            if (table is null)
                return DefaultTables.GetValue(commandBuilder, static _ => new())
                    .GetOrAdd(type, static (key, builder) => new TableStatements(builder, key, null), commandBuilder);

            var current = Volatile.Read(ref statements);
            if (current is null || !ReferenceEquals(current.CommandBuilder, commandBuilder))
            {
                current = new TableStatements(commandBuilder, type, table);
                Volatile.Write(ref statements, current);
            }

            return current;
        }
    }

    /// <summary>
    ///     The statements of one type in one table, each built when first asked for and kept for as
    ///     long as this object is: as long as the command builder for the default table of the type,
    ///     as long as the view for a table named at run time, which must leave nothing behind.
    ///
    ///     <para>
    ///     Without a table, the statements are those the command builder gives for the descriptor of the
    ///     default table of the type, as its formatter describes it. With one,
    ///     they are built from a descriptor of that table, which only a
    ///     <see cref="RelationalCommandBuilder"/> can be asked for.
    ///     </para>
    /// </summary>
    internal sealed class TableStatements(ICommandBuilder commandBuilder, Type type, TableName? table)
    {
        private TableDescriptor? descriptor;
        private TextStatement? tableExists;
        private TextStatement? dropTable;
        private TextStatement? createTable;
        private TextStatement? insert;
        private TextStatement? update;
        private TextStatement? delete;
        private TextStatement? select;
        private TextStatement? selectByKey;
        private ConcurrentDictionary<string, TextStatement>? updateColumns;
        private ConcurrentDictionary<Type, TextStatement>? filters;
        private ConcurrentDictionary<Type, TextStatement>? singles;
        private ConcurrentDictionary<string, (UpsertDescriptor Descriptor, TextStatement Statement)>? upserts;
        private ConcurrentDictionary<string, (UpsertDescriptor Descriptor, TextStatement Statement)>? insertsIfNotExists;

        public ICommandBuilder CommandBuilder => commandBuilder;

        public TextStatement TableExists => tableExists ??= commandBuilder.GetTableExistsStatement(Descriptor);

        public TextStatement DropTable => dropTable ??= commandBuilder.GetDropTableStatement(Descriptor);

        public TextStatement CreateTable => createTable ??= commandBuilder.GetCreateTableStatement(Descriptor);

        public TextStatement Insert => insert ??= commandBuilder.GetInsertStatement(Descriptor);

        public TextStatement Update => update ??= commandBuilder.GetUpdateStatement(Descriptor);

        public TextStatement Delete => delete ??= commandBuilder.GetDeleteStatement(Descriptor);

        public TextStatement Select => select ??= commandBuilder.GetQueryStatement(Descriptor);

        public TextStatement SelectByKey => selectByKey ??= commandBuilder.GetQueryByKeyStatement(Descriptor);

        public TextStatement UpdateColumn(string columnName)
            => LazyInitializer.EnsureInitialized(ref updateColumns).GetOrAdd(columnName, name => commandBuilder.GetUpdateColumnStatement(Descriptor, name));

        public TextStatement SelectBy(Type filterType)
            => LazyInitializer.EnsureInitialized(ref filters).GetOrAdd(filterType, filter => commandBuilder.GetQueryStatement(Descriptor, filter));

        /// <summary>As <see cref="SelectBy"/>, for a caller that reads one row.</summary>
        public TextStatement SelectSingleBy(Type filterType)
            => LazyInitializer.EnsureInitialized(ref singles).GetOrAdd(filterType, filter => commandBuilder.GetQuerySingleStatement(Descriptor, filter));

        /// <summary>
        ///     The statement of an upsert and what it is written from. match and insertOnly are names of
        ///     properties, no match meaning the primary key.
        /// </summary>
        public (UpsertDescriptor Descriptor, TextStatement Statement) Upsert(IReadOnlyList<string>? match, IReadOnlyList<string>? insertOnly)
            => Kept(ref upserts, match, insertOnly, static (builder, upsert) => builder.GetUpsertStatement(upsert));

        /// <summary>As <see cref="Upsert"/>, for <c>InsertIfNotExists</c>.</summary>
        public (UpsertDescriptor Descriptor, TextStatement Statement) InsertIfNotExists(IReadOnlyList<string>? match)
            => Kept(ref insertsIfNotExists, match, null, static (builder, upsert) => builder.GetInsertIfNotExistsStatement(upsert));

        //One statement for each pair of lists. A refusal is thrown again on the next call: nothing is kept.
        private (UpsertDescriptor Descriptor, TextStatement Statement) Kept(
            ref ConcurrentDictionary<string, (UpsertDescriptor Descriptor, TextStatement Statement)>? kept,
            IReadOnlyList<string>? match, IReadOnlyList<string>? insertOnly,
            Func<ICommandBuilder, UpsertDescriptor, TextStatement> write)
        {
            //No property name holds a comma or a semicolon.
            var lists = (match is null ? string.Empty : string.Join(',', match) + ';') + string.Join(',', insertOnly ?? []);

            return LazyInitializer.EnsureInitialized(ref kept).GetOrAdd(lists, _ =>
            {
                var upsert = UpsertDescriptor.Create(Descriptor, match, insertOnly);
                return (upsert, write(commandBuilder, upsert));
            });
        }

        //Not kept: the text depends on how many keys there are, and the values travel with it.
        public TextStatement SelectByKeys(IEnumerable<object> keys)
            => commandBuilder.GetQueryByKeysStatement(Descriptor, keys);

        /// <summary>The descriptor of the table the rows go to.</summary>
        public TableDescriptor Descriptor => descriptor ??= table is null
            ? TableDescriptorFactory.Create(type, commandBuilder.DatabaseFormatter)
            : TableDescriptorFactory.Create(type, Relational).MoveTo(table, Relational);

        /// <summary>
        ///     The bulk insert of a builder that is called through the interface: the library calls
        ///     <see cref="RelationalCommandBuilder.BulkInsertInto"/> itself for the others, with the
        ///     descriptor of the table.
        /// </summary>
        public Task BulkInsert<TIn>(DbConnection connection, IEnumerable<TIn> items, DatabaseOptions options, DbTransaction? transaction, CancellationToken cancellationToken)
        {
            if (table is null)
                return commandBuilder.BulkInsert(connection, items, options, cancellationToken, transaction);

            //Not virtual, so only a class that implements the interface again can have taken it over,
            //and its own has no way to be told the table.
            Func<DbConnection, IEnumerable<TIn>, DatabaseOptions, CancellationToken, DbTransaction?, Task> bulkInsert = ((ICommandBuilder)Relational).BulkInsert;
            throw Refused($"'{bulkInsert.Method.DeclaringType!.Name}' has a {nameof(ICommandBuilder.BulkInsert)} of its own, which cannot be given another table.");
        }

        private RelationalCommandBuilder Relational => commandBuilder as RelationalCommandBuilder
            ?? throw Refused($"'{commandBuilder.GetType().Name}' does not derive from {nameof(RelationalCommandBuilder)}.");

        private DatabaseException Refused(string reason)
            => new($"The table '{table!.Name}' cannot be used for '{type.Name}': {reason}");
    }
}
