using System.Collections.Concurrent;
using System.Data.Common;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;
using cl2j.Database.Exceptions;

namespace cl2j.Database.CommandBuilders
{
    /// <summary>
    ///     The statements one view builds, for the command builder that serves its connections.
    /// </summary>
    internal sealed class ViewStatements(Type type, TableName? table)
    {
        private TableStatements? statements;

        public TableStatements For(ICommandBuilder commandBuilder)
        {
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
    ///     long as the view is. Nothing here is process-wide: a table name only known at run time must
    ///     leave nothing behind.
    ///
    ///     <para>
    ///     Without a table, the statements are those the command builder gives for the type. With one,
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

        public ICommandBuilder CommandBuilder => commandBuilder;

        public TextStatement TableExists => tableExists ??= table is null
            ? commandBuilder.GetTableExistsStatement(type)
            : Moved<Func<TableDescriptor, TextStatement>>((Func<Type, TextStatement>)Contract.GetTableExistsStatement, Relational.GetTableExistsStatement)(Descriptor);

        public TextStatement DropTable => dropTable ??= table is null
            ? commandBuilder.GetDropTableStatement(type)
            : Moved<Func<TableDescriptor, TextStatement>>((Func<Type, TextStatement>)Contract.GetDropTableStatement, Relational.GetDropTableStatement)(Descriptor);

        public TextStatement CreateTable => createTable ??= table is null
            ? commandBuilder.GetCreateTableStatement(type)
            : Moved<Func<TableDescriptor, TextStatement>>((Func<Type, TextStatement>)Contract.GetCreateTableStatement, Relational.GetCreateTableStatement)(Descriptor);

        public TextStatement Insert => insert ??= table is null
            ? commandBuilder.GetInsertStatement(type)
            : Moved<Func<TableDescriptor, TextStatement>>((Func<Type, TextStatement>)Contract.GetInsertStatement, Relational.GetInsertStatement)(Descriptor);

        public TextStatement Update => update ??= table is null
            ? commandBuilder.GetUpdateStatement(type)
            : Moved<Func<TableDescriptor, TextStatement>>((Func<Type, TextStatement>)Contract.GetUpdateStatement, Relational.GetUpdateStatement)(Descriptor);

        public TextStatement Delete => delete ??= table is null
            ? commandBuilder.GetDeleteStatement(type)
            : Moved<Func<TableDescriptor, TextStatement>>((Func<Type, TextStatement>)Contract.GetDeleteStatement, Relational.GetDeleteStatement)(Descriptor);

        public TextStatement Select => select ??= table is null
            ? commandBuilder.GetQueryStatement(type)
            : Moved<Func<TableDescriptor, TextStatement>>((Func<Type, TextStatement>)Contract.GetQueryStatement, Relational.GetQueryStatement)(Descriptor);

        public TextStatement SelectByKey => selectByKey ??= table is null
            ? commandBuilder.GetQueryByKeyStatement(type)
            : Moved<Func<TableDescriptor, TextStatement>>((Func<Type, TextStatement>)Contract.GetQueryByKeyStatement, Relational.GetQueryByKeyStatement)(Descriptor);

        public TextStatement UpdateColumn(string columnName)
            => LazyInitializer.EnsureInitialized(ref updateColumns).GetOrAdd(columnName, name => table is null
                ? commandBuilder.GetUpdateColumnStatement(type, name)
                : Moved<Func<TableDescriptor, string, TextStatement>>((Func<Type, string, TextStatement>)Contract.GetUpdateColumnStatement, Relational.GetUpdateColumnStatement)(Descriptor, name));

        public TextStatement SelectBy(Type filterType)
            => LazyInitializer.EnsureInitialized(ref filters).GetOrAdd(filterType, filter => table is null
                ? commandBuilder.GetQueryStatement(type, filter)
                : Moved<Func<TableDescriptor, Type, TextStatement>>((Func<Type, Type, TextStatement>)Contract.GetQueryStatement, Relational.GetQueryStatement)(Descriptor, filter));

        //Not kept: the text depends on how many keys there are, and the values travel with it.
        public TextStatement SelectByKeys(IEnumerable<object> keys)
            => table is null
                ? commandBuilder.GetQueryByKeysStatement(type, keys)
                : Moved<Func<TableDescriptor, IEnumerable<object>, TextStatement>>((Func<Type, IEnumerable<object>, TextStatement>)Contract.GetQueryByKeysStatement, Relational.GetQueryByKeysStatement)(Descriptor, keys);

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
            Func<DbConnection, IEnumerable<TIn>, DatabaseOptions, CancellationToken, DbTransaction?, Task> bulkInsert = Contract.BulkInsert;
            throw Refused($"'{bulkInsert.Method.DeclaringType!.Name}' has a {nameof(ICommandBuilder.BulkInsert)} of its own, which cannot be given another table.");
        }

        private RelationalCommandBuilder Relational => commandBuilder as RelationalCommandBuilder
            ?? throw Refused($"'{commandBuilder.GetType().Name}' does not derive from {nameof(RelationalCommandBuilder)}.");

        //The builder as the library calls it for the default table.
        private ICommandBuilder Contract => Relational;

        /// <summary>
        ///     The statement method that takes a table, refused when the provider changed the one that
        ///     takes a type without it: the statement of the library would run where the provider means
        ///     its own to.
        /// </summary>
        private TMethod Moved<TMethod>(Delegate byType, TMethod byTable) where TMethod : Delegate
        {
            var typeOwner = byType.Method.DeclaringType!;
            var tableOwner = byTable.Method.DeclaringType!;
            if (typeOwner.IsSubclassOf(tableOwner))
                throw Refused($"'{typeOwner.Name}' overrides {byType.Method.Name}(Type) and not the overload that takes a {nameof(TableDescriptor)}. Override that one.");

            return byTable;
        }

        private DatabaseException Refused(string reason)
            => new($"The table '{table!.Name}' cannot be used for '{type.Name}': {reason}");
    }
}
