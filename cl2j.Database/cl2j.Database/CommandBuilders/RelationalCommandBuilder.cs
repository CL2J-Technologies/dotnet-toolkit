using System.Collections.Concurrent;
using System.Data.Common;
using cl2j.Database.Configuration;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;
using cl2j.Database.Exceptions;
using cl2j.Database.Helpers;
using cl2j.Database.Keys;
using cl2j.Database.TypeHandlers;

namespace cl2j.Database.CommandBuilders
{
    /// <summary>
    ///     A default implementation of <see cref="ICommandBuilder"/> and <see cref="IDatabaseFormatter"/>
    ///     for a relational database that speaks SQL close to SQL Server's. A provider derives from it
    ///     and implements only what differs: how identifiers are quoted, how CLR types map to column
    ///     types, how a key is declared, how the generated identity is read back, and how rows are bulk
    ///     loaded.
    ///
    ///     <para>
    ///     Every statement is built by <see cref="CommandBuilderHelpers"/> through this class's
    ///     formatter members, so a provider changes the text of a statement by overriding one of
    ///     those members, or the statement method itself (all are <c>virtual</c>).
    ///     </para>
    ///
    ///     <para>
    ///     Each statement method takes the <see cref="TableDescriptor"/> of the table it is for: the
    ///     one of the default table of a type, or of another table a view was given. Override it to
    ///     change a statement for every table. These members are those of
    ///     <see cref="ICommandBuilder"/>: the library asks for them with the descriptor of the table.
    ///     </para>
    ///
    ///     <para>
    ///     What a provider must implement: <see cref="Support"/>, <see cref="QuoteIdentifier"/>,
    ///     <see cref="MapClrType"/>, <see cref="GetJsonColumnType"/>, <see cref="IdentityKeyDeclaration"/>,
    ///     <see cref="GuidKeyDeclaration"/>, <see cref="GetIdentityRetrieval"/>, <see cref="WriteBulkAsync"/>,
    ///     and one of <see cref="DefaultSchemaName"/> or <see cref="CurrentSchemaExpression"/>.
    ///     Optional: <see cref="MaxKeysPerStatement"/>, <see cref="PrepareParameter"/>,
    ///     <see cref="CreateTypeMapper"/>, the key rules <see cref="IsServerSuppliedType"/> and
    ///     <see cref="HasIdentityReadBack"/>, and any virtual member.
    ///     </para>
    /// </summary>
    public abstract class RelationalCommandBuilder : ICommandBuilder, IDatabaseFormatter
    {
        //The mapper every other one starts from: the registered handlers and MapClrType.
        private readonly BuiltInTypeMapper builtInTypeMapper;

        //What CreateTypeMapper made of it, and what UseTypeMapper made of that.
        private TypeMapper? providerTypeMapper;
        private TypeMapper? consumerTypeMapper;

        /// <summary>A command builder, for a provider to derive from.</summary>
        protected RelationalCommandBuilder()
        {
            builtInTypeMapper = new BuiltInTypeMapper(this);
        }

        //The registration of the database this builder was given to; null until it is given to one.
        //It holds a name only: the builder keeps no container alive.
        private DatabaseExtensions.DatabaseRegistration? database;

        //Gives the builder to a database unless one has it already: returns the registration that holds it.
        internal DatabaseExtensions.DatabaseRegistration Claim(DatabaseExtensions.DatabaseRegistration claimant)
            => Interlocked.CompareExchange(ref database, claimant, null) ?? claimant;

        //The tables MapTable gave this database, set when it is created; null when it has none.
        internal IReadOnlyDictionary<Type, TableName>? TableMappings { get; set; }

        internal TableName? MappedTable(Type type) => TableMappings?.GetValueOrDefault(type);

        //IsServerSuppliedType, for the descriptor factory.
        internal bool ServerSupplies(Type storedType) => IsServerSuppliedType(storedType);

        //What Entity<T> recorded for each type on this database, set when it is created; null when
        //it has none.
        internal IReadOnlyDictionary<Type, EntityConfiguration>? EntityConfigurations { get; set; }

        internal EntityConfiguration? ConfigurationOf(Type type) => EntityConfigurations?.GetValueOrDefault(type);

        //The rules Conventions recorded for this database, set when it is created; null when it has
        //none.
        internal ModelConventions? Conventions { get; set; }

        //The generator of each type Entity<T>().Key(...).Generated<TGenerator>() named on this
        //database, resolved from its service provider when it is created; null when it has none.
        //The builder keeps the generators, not the provider: the static descriptor cache holds every
        //builder, and a builder that held its container would keep every container alive.
        internal IReadOnlyDictionary<Type, IKeyGenerator>? ConfiguredKeyGenerators { get; set; }

        //The generator of each type [Column(KeyGenerator = ...)] named, one for this database, made
        //on first use. Lazy: a concurrent first use makes exactly one, and two instances of one
        //generator could hand out the same key twice.
        private readonly ConcurrentDictionary<Type, Lazy<IKeyGenerator>> attributeKeyGenerators = new();

        internal IKeyGenerator AttributeKeyGenerator(Type type, Func<IKeyGenerator> create)
            => attributeKeyGenerators.GetOrAdd(type, _ => new Lazy<IKeyGenerator>(create)).Value;

        #region ICommandBuilder

        /// <summary>
        ///     True when this builder serves the connection, which is how
        ///     <see cref="Databases.IDatabase.Use"/> refuses a connection of another provider. Test the
        ///     connection's type: SQL Server <c>connection is SqlConnection</c>, MySQL <c>MySqlConnection</c>,
        ///     PostgreSQL <c>NpgsqlConnection</c>.
        /// </summary>
        public abstract bool Support(DbConnection connection);

        /// <summary>
        ///     This builder: it is its own formatter.
        /// </summary>
        public IDatabaseFormatter DatabaseFormatter => this;

        /// <summary>
        ///     The type handlers registered on the database this builder serves, set when it is created
        ///     through dependency injection; <c>null</c> when it has none.
        /// </summary>
        public TypeHandlerCollection? TypeHandlers { get; internal set; }

        /// <summary>
        ///     The type mapper of this provider, made from the built-in one: <c>GetHandler</c> is the
        ///     handler registered on the database for the property's type, and <c>GetColumnType</c>
        ///     what that handler declares, else <see cref="MapClrType"/> of the stored type. The default
        ///     returns <paramref name="builtIn"/>. Override it to give columns handlers of the
        ///     provider's own, such as for a driver that hands a type over in another shape, usually by
        ///     returning a <see cref="DelegatingTypeMapper"/> over <paramref name="builtIn"/>.
        ///     <c>UseTypeMapper</c> is given what this returns.
        /// </summary>
        /// <remarks>Called when the mapper is first needed, never from the constructor.</remarks>
        /// <param name="builtIn">The mapper built from the registered handlers and <see cref="MapClrType"/>.</param>
        protected virtual TypeMapper CreateTypeMapper(TypeMapper builtIn) => builtIn;

        private TypeMapper ProviderTypeMapper => Volatile.Read(ref providerTypeMapper) ?? CreateProviderTypeMapper();

        //Apart from the property: its lambda would otherwise be allocated on every read.
        private TypeMapper CreateProviderTypeMapper()
            => LazyInitializer.EnsureInitialized(ref providerTypeMapper, () => CreateTypeMapper(builtInTypeMapper)
                ?? throw new DatabaseException($"'{GetType().Name}.{nameof(CreateTypeMapper)}' returned null."));

        /// <summary>
        ///     The type mapper of this database when it is not the built-in one; <c>null</c> leaves
        ///     columns to the registered handlers and <see cref="MapClrType"/>.
        /// </summary>
        internal TypeMapper? CustomTypeMapper
        {
            get
            {
                var mapper = consumerTypeMapper ?? ProviderTypeMapper;
                return ReferenceEquals(mapper, builtInTypeMapper) ? null : mapper;
            }
        }

        //Composed from the mapper of the provider every time, in the order of registration.
        internal void UseTypeMappers(IReadOnlyList<Func<TypeMapper, TypeMapper>> mappers, string database)
        {
            if (mappers.Count == 0)
                return;

            var mapper = ProviderTypeMapper;
            foreach (var next in mappers)
                mapper = next(mapper) ?? throw new DatabaseException($"A type mapper factory registered on {database} returned null.");

            consumerTypeMapper = mapper;
        }

        /// <summary>
        ///     The most keys a single query-by-keys statement carries. Defaults to
        ///     <see cref="QueryKeyBatches.MaxKeysPerStatement"/> (2000), which fits under the
        ///     smallest parameter limit of the three known providers (SQL Server 2100; PostgreSQL
        ///     65,535; MySQL has no practical one). Override to batch less or more. Must be greater
        ///     than zero.
        /// </summary>
        public virtual int MaxKeysPerStatement => QueryKeyBatches.MaxKeysPerStatement;

        /// <summary>
        ///     Called for every parameter the library binds, after it has set value, type, size and
        ///     precision and before the command runs. The default does nothing. PostgreSQL overrides
        ///     it to convert a <c>DateTimeOffset</c> to UTC and to mark a JSON column as <c>jsonb</c>.
        ///     Not called by the bulk path, which writes values itself.
        /// </summary>
        public virtual void PrepareParameter(DbParameter parameter, ColumnDescriptor? column) { }

        /// <summary>
        ///     Asks <c>INFORMATION_SCHEMA.TABLES</c> whether the table is there, as one scalar
        ///     (1 or 0). The catalog is queried rather than the table itself so that a failure of any
        ///     other kind (dropped connection, timeout, missing permission) is an exception, not "no".
        ///
        ///     <para>
        ///     It used to be <c>SELECT TOP 1 *</c> against the table itself, with the caller
        ///     catching every exception and reading one as "no". Anything that went wrong therefore
        ///     came back as "the table does not exist": a dropped connection, a timeout, a missing
        ///     SELECT permission. <c>CreateTableIfRequired</c> would then try to create a table that
        ///     was already there. See issue #27's neighbours.
        ///     </para>
        ///
        ///     <para>
        ///     The schema predicate is <c>@tableSchema</c> when the table names a schema, or when
        ///     <see cref="DefaultSchemaName"/> is not <c>null</c> (then the table's schema, else that
        ///     name, is bound). Otherwise it is <see cref="CurrentSchemaExpression"/>, evaluated by
        ///     the server, and no schema parameter is bound.
        ///     </para>
        /// </summary>
        public virtual TextStatement GetTableExistsStatement(TableDescriptor table)
        {
            ArgumentNullException.ThrowIfNull(table);

            //A schema is bound when someone names one; otherwise the server's current one decides,
            //unless the provider has a fixed default (SQL Server puts a table in dbo).
            var schema = table.Schema ?? DefaultSchemaName;
            var schemaPredicate = schema is null ? CurrentSchemaExpression : FormatParameterName("tableSchema");

            var statement = new TextStatement
            {
                TableDescriptor = table,
                Text = $"""
                    SELECT CASE WHEN EXISTS (
                        SELECT 1 FROM INFORMATION_SCHEMA.TABLES
                        WHERE TABLE_NAME = {FormatParameterName("tableName")} AND TABLE_SCHEMA = {schemaPredicate}
                    ) THEN 1 ELSE 0 END
                    """
            };

            statement.Parameters.Add(new StatementParameter("tableName", table.Name));
            if (schema is not null)
                statement.Parameters.Add(new StatementParameter("tableSchema", schema));

            return statement;
        }

        /// <summary>
        ///     The schema a table lands in when its type names none, for a server where that is a
        ///     fixed name. SQL Server returns <c>"dbo"</c>. The default is <c>null</c>, which makes
        ///     <see cref="GetTableExistsStatement(TableDescriptor)"/> use <see cref="CurrentSchemaExpression"/>.
        /// </summary>
        protected virtual string? DefaultSchemaName => null;

        /// <summary>
        ///     A SQL expression for the schema the connection currently resolves unqualified names
        ///     in, used when the type names no schema and <see cref="DefaultSchemaName"/> is
        ///     <c>null</c>. MySQL returns <c>DATABASE()</c> (it calls a database what others call a
        ///     schema), PostgreSQL <c>current_schema()</c>. A provider must override this or
        ///     <see cref="DefaultSchemaName"/>; the default throws.
        /// </summary>
        protected virtual string CurrentSchemaExpression
            => throw new NotSupportedException($"'{GetType().Name}' must override either DefaultSchemaName or CurrentSchemaExpression so the table-exists statement knows which schema to look in.");

        /// <summary>
        ///     <c>DROP TABLE</c> of the table.
        /// </summary>
        public virtual TextStatement GetDropTableStatement(TableDescriptor table)
        {
            ArgumentNullException.ThrowIfNull(table);

            return CommandBuilderHelpers.GetDropTableStatement(table, this);
        }

        /// <summary>
        ///     <c>CREATE TABLE</c> for the table, with column types from <see cref="GetColumnDataType"/>
        ///     and key declarations from <see cref="GetColumnKeyType"/>.
        /// </summary>
        public virtual TextStatement GetCreateTableStatement(TableDescriptor table)
        {
            ArgumentNullException.ThrowIfNull(table);

            return CommandBuilderHelpers.GetCreateTableStatement(table, this);
        }

        /// <summary>
        ///     Whether the server can supply the value of a key stored as this type. It decides the
        ///     source of a single key nothing else is said about: <c>KeySource.Server</c> for such a
        ///     type, <c>KeySource.Caller</c> for any other. It also decides which keys may be declared
        ///     <c>KeySource.Server</c>. The default answers true for <c>int</c>, <c>long</c> and
        ///     <c>Guid</c>.
        ///
        ///     <para>
        ///     The <c>INSERT</c> and the bulk insert leave such a key out, and <c>CREATE TABLE</c>
        ///     asks the server to fill it in (<see cref="GetColumnKeyType"/>). A provider that adds a
        ///     type says with <see cref="HasIdentityReadBack"/> whether its value can be read back.
        ///     </para>
        /// </summary>
        /// <remarks>Asked when a type is described, once per type: the answer must not change.</remarks>
        /// <param name="storedType">
        ///     <see cref="ColumnDescriptor.StoredType"/> as it is: <c>Nullable&lt;T&gt;</c> for a nullable
        ///     property.
        /// </param>
        protected virtual bool IsServerSuppliedType(Type storedType)
            => KeyRules.IsServerSuppliedByDefault(storedType);

        /// <summary>
        ///     Whether the value the server gave a key is read back after an insert: the insert is then
        ///     followed by <see cref="GetIdentityRetrieval"/>, and <c>Insert</c> writes the value on the
        ///     item. The library only asks about a key the server supplies
        ///     (<see cref="ColumnDescriptor.KeySource"/>). The default answers true unless the key is
        ///     stored as a <c>Guid</c> or a string: both come from a column default
        ///     (<see cref="GetColumnKeyType"/>), which no "last identity" function reports.
        ///     <c>BulkInsert</c> reads nothing back.
        /// </summary>
        /// <param name="column">The key.</param>
        public virtual bool HasIdentityReadBack(ColumnDescriptor column)
            => KeyRules.IsReadBackByDefault(column);

        /// <summary>
        ///     The insert, followed by <see cref="GetIdentityRetrieval"/> when the table has a key the
        ///     server supplies and <see cref="HasIdentityReadBack"/> reads back, so that executing the
        ///     statement as a scalar returns the value the server picked. By default that is an
        ///     <c>int</c> or <c>long</c> identity: any other key travels in the insert, and a Guid or
        ///     string key the server supplies comes from a column default, so neither gets a suffix.
        ///
        ///     <para>
        ///     <c>Insert</c> ends in <c>ExecuteScalarAsync</c> and returns what it gets, and
        ///     <c>Insert&lt;TIn, TOut&gt;</c> exists to hand that value back typed. A plain
        ///     <c>INSERT ... VALUES</c> produces no result set, so both returned nothing — always
        ///     <c>null</c>, always <c>default</c>. The one thing a caller wants after inserting a
        ///     row with a generated key was the one thing they could not get.
        ///     </para>
        /// </summary>
        public virtual TextStatement GetInsertStatement(TableDescriptor table)
        {
            ArgumentNullException.ThrowIfNull(table);

            var statement = CommandBuilderHelpers.GetInsertStatement(table, this);
            if (!HasColumnsToWrite(table))
                statement.Text = GetInsertDefaultsText(table);

            var identity = KeyRules.ReadBackKey(statement.TableDescriptor, this);
            if (identity is not null)
                statement.Text += GetIdentityRetrieval(statement.TableDescriptor, identity);

            return statement;
        }

        /// <summary>
        ///     What follows <c>INSERT INTO &lt;table&gt;</c> to store a row made only of the defaults of
        ///     its columns, for a table with nothing to write: every column of it is a key the server
        ///     supplies. <c>DEFAULT VALUES</c> by default, which SQL Server and PostgreSQL take; MySQL
        ///     has no such clause and says <c>() VALUES ()</c>. An insert with an empty column list is
        ///     refused by all three servers but MySQL.
        /// </summary>
        protected virtual string InsertDefaultsClause => "DEFAULT VALUES";

        //Whether an INSERT of the table has a column to write: a column that is not a key the server
        //supplies.
        private static bool HasColumnsToWrite(TableDescriptor table)
            => table.Columns.Any(c => c.KeySource != KeySource.Server);

        private string GetInsertDefaultsText(TableDescriptor table)
            => $"INSERT INTO {table.NameFormatted} {InsertDefaultsClause}";

        /// <summary>
        ///     The text appended to the insert to read back the identity just generated, for a key
        ///     <see cref="HasIdentityReadBack"/> answers true for (by default an <c>int</c> or
        ///     <c>long</c> one). Include the separator the server needs.
        ///
        ///     <para>
        ///     Invariant: executing the whole statement as a scalar must yield exactly one scalar
        ///     (the identity), because the caller reads the first column of the first row. The value
        ///     may be any numeric type: the library converts it to the type the caller asked for.
        ///     </para>
        ///
        ///     <para>
        ///     SQL Server: <c>;SELECT CAST(SCOPE_IDENTITY() AS int)</c> (<c>bigint</c> for a
        ///     <c>long</c> key). MySQL: <c>;SELECT LAST_INSERT_ID()</c>. PostgreSQL:
        ///     <c> RETURNING "Id"</c>.
        ///     </para>
        /// </summary>
        /// <param name="table">The table inserted into.</param>
        /// <param name="identity">The key to read back, as selected by <see cref="HasIdentityReadBack"/>.</param>
        protected abstract string GetIdentityRetrieval(TableDescriptor table, ColumnDescriptor identity);

        /// <summary>
        ///     <c>UPDATE</c> of every non-key column, filtered by the keys.
        /// </summary>
        public virtual TextStatement GetUpdateStatement(TableDescriptor table)
        {
            ArgumentNullException.ThrowIfNull(table);

            return CommandBuilderHelpers.GetUpdateStatement(table, this);
        }

        /// <summary>
        ///     <c>UPDATE</c> of one named non-key column, filtered by the keys.
        /// </summary>
        public virtual TextStatement GetUpdateColumnStatement(TableDescriptor table, string columnName)
        {
            ArgumentNullException.ThrowIfNull(table);

            return CommandBuilderHelpers.GetUpdateColumnStatement(table, columnName, this);
        }

        /// <summary>
        ///     <c>DELETE</c> filtered by the keys.
        /// </summary>
        public virtual TextStatement GetDeleteStatement(TableDescriptor table)
        {
            ArgumentNullException.ThrowIfNull(table);

            return CommandBuilderHelpers.GetDeleteStatement(table, this);
        }

        /// <summary>
        ///     <c>SELECT</c> of every column of the table, unfiltered. The filtered and by-key
        ///     statements do not call it: each is overridden on its own.
        /// </summary>
        public virtual TextStatement GetQueryStatement(TableDescriptor table)
        {
            ArgumentNullException.ThrowIfNull(table);

            return CommandBuilderHelpers.GetQueryStatement(table, this);
        }

        /// <summary>
        ///     <c>SELECT</c> filtered by one equality predicate per column of <paramref name="paramType"/>.
        /// </summary>
        public virtual TextStatement GetQueryStatement(TableDescriptor table, Type paramType)
        {
            ArgumentNullException.ThrowIfNull(table);

            return CommandBuilderHelpers.GetQueryStatement(table, paramType, this);
        }

        /// <summary>
        ///     The <c>SELECT</c> of <c>Exists(filter)</c> and <c>QuerySingle(filter)</c>, which read one
        ///     row. Here it is the text of <see cref="GetQueryStatement(TableDescriptor, Type)"/>,
        ///     unchanged. A provider overrides it to ask the server for one row, and only limits the text
        ///     it writes itself: an override of <see cref="GetQueryStatement(TableDescriptor, Type)"/>
        ///     keeps what it wrote.
        /// </summary>
        public virtual TextStatement GetQuerySingleStatement(TableDescriptor table, Type paramType)
        {
            ArgumentNullException.ThrowIfNull(table);

            //Through the interface, which a builder may have taken over by implementing it again.
            return ((ICommandBuilder)this).GetQueryStatement(table, paramType);
        }

        /// <summary>
        ///     The statement of <c>Upsert</c>; what it must answer is what
        ///     <see cref="ICommandBuilder.GetUpsertStatement"/> says. A provider overrides it: here it
        ///     refuses.
        /// </summary>
        /// <exception cref="NotSupportedException">The builder writes no such statement.</exception>
        public virtual TextStatement GetUpsertStatement(UpsertDescriptor upsert)
            => throw new NotSupportedException($"'{GetType().Name}' does not support Upsert: it writes no statement for it.");

        /// <summary>
        ///     The statement of <c>InsertIfNotExists</c>; what it must answer is what
        ///     <see cref="ICommandBuilder.GetInsertIfNotExistsStatement"/> says. A provider overrides it:
        ///     here it refuses.
        /// </summary>
        /// <exception cref="NotSupportedException">The builder writes no such statement.</exception>
        public virtual TextStatement GetInsertIfNotExistsStatement(UpsertDescriptor upsert)
            => throw new NotSupportedException($"'{GetType().Name}' does not support InsertIfNotExists: it writes no statement for it.");

        //The provider's reading of an error of an upsert, for one whose own message would not say
        //what happened. Null leaves the error as it is.
        internal virtual DatabaseException? UpsertFailure(DbException error, TableDescriptor table) => null;

        //Whether an error ends the transaction of the connection for every statement after it, so that
        //a second run cannot write outside a transaction the library was not told of.
        internal virtual bool RefusesStatementsInAFailedTransaction => false;

        //A server the library has no reference to is read by its SQLSTATE: these are PostgreSQL's.
        internal virtual RunAgain RunAgainAfter(DbException error) => error.SqlState switch
        {
            "23505" => RunAgain.Once,
            "40P01" => RunAgain.Again,
            _ => RunAgain.Never
        };

        /// <summary>
        ///     <c>SELECT</c> filtered by the key column(s).
        /// </summary>
        public virtual TextStatement GetQueryByKeyStatement(TableDescriptor table)
        {
            ArgumentNullException.ThrowIfNull(table);

            return CommandBuilderHelpers.GetQueryByKeyStatement(table, this);
        }

        /// <summary>
        ///     <c>SELECT</c> filtered by <c>key IN (...)</c> with one generated parameter per value.
        ///     The table must have exactly one key. The caller splits long lists by
        ///     <see cref="MaxKeysPerStatement"/>.
        /// </summary>
        public virtual TextStatement GetQueryByKeysStatement(TableDescriptor table, IEnumerable<object> values)
        {
            ArgumentNullException.ThrowIfNull(table);

            return CommandBuilderHelpers.GetQueryByKeysStatement(table, values, this);
        }

        /// <summary>
        ///     The shared preamble of a bulk insert: it builds the descriptor, selects the columns an
        ///     <c>INSERT</c> would write (everything except what the server supplies, see
        ///     <see cref="IsServerSuppliedType"/>) and hands
        ///     <see cref="WriteBulkAsync"/> a reader over the items, which are read as they are
        ///     written. The timeout is that of <paramref name="options"/>; an operation of a
        ///     database, a session or a table view passes the options of its database. Not virtual: a
        ///     provider's work goes in <see cref="WriteBulkAsync"/>.
        /// </summary>
        /// <exception cref="ArgumentNullException"><paramref name="items"/> or <paramref name="options"/> is null.</exception>
        public Task BulkInsert<TIn>(DbConnection connection, IEnumerable<TIn> items, DatabaseOptions options, CancellationToken cancellationToken, DbTransaction? transaction = null)
            => BulkInsertInto(connection, TableDescriptorFactory.Create(typeof(TIn), this), items, options, transaction, false, cancellationToken);

        internal async Task BulkInsertInto<TIn>(DbConnection connection, TableDescriptor tableDescriptor, IEnumerable<TIn> items, DatabaseOptions options, DbTransaction? transaction, bool openedForThisCall, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(items);
            ArgumentNullException.ThrowIfNull(options);

            //The same columns as INSERT: only the keys the server fills in are left out.
            var columns = tableDescriptor.Columns.Where(c => c.KeySource != KeySource.Server).ToList();

            //Nothing to write: each item is a row of defaults, which no provider's bulk path can send.
            if (columns.Count == 0)
            {
                await InsertDefaultRowsAsync(connection, transaction, tableDescriptor, items.Count(), options.GetBulkInsertTimeoutSeconds(connection.ConnectionTimeout), cancellationToken);
                return;
            }

            await using var rows = new EntityDataReader<TIn>(columns, items);
            //Held while the write runs, and released before the source is: it reads nothing until then.
            using var writing = BulkWriteGuard.Enter(connection);
            var timeout = options.GetBulkInsertTimeoutSeconds(connection.ConnectionTimeout);

            await WriteBulkAsync(new BulkWrite(connection, transaction, tableDescriptor, columns, rows, timeout, openedForThisCall), cancellationToken);
        }

        //Statements sent together by InsertDefaultRowsAsync: more makes a long text for no gain.
        private const int DefaultRowsPerCommand = 1000;

        //One row of defaults for each item, in batches of statements and all or none, as the bulk
        //path of a provider is: the caller's transaction is used as it is, and without one the rows
        //are written in a transaction of their own, rolled back on a failure. The items are counted
        //and not kept: a failing source stores nothing.
        private async Task InsertDefaultRowsAsync(DbConnection connection, DbTransaction? transaction, TableDescriptor table, int count, int timeoutSeconds, CancellationToken cancellationToken)
        {
            if (count == 0)
                return;

            if (transaction is not null)
            {
                await InsertDefaultRowsAsync(connection, transaction, GetInsertDefaultsText(table), count, timeoutSeconds, cancellationToken);
                return;
            }

            //Disposing a transaction that was not committed rolls it back.
            await using var own = await connection.BeginTransactionAsync(cancellationToken);
            await InsertDefaultRowsAsync(connection, own, GetInsertDefaultsText(table), count, timeoutSeconds, cancellationToken);
            await own.CommitAsync(cancellationToken);
        }

        private static async Task InsertDefaultRowsAsync(DbConnection connection, DbTransaction transaction, string insert, int count, int timeoutSeconds, CancellationToken cancellationToken)
        {
            for (var done = 0; done < count; done += DefaultRowsPerCommand)
            {
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandTimeout = timeoutSeconds;
                command.CommandText = string.Join(';', Enumerable.Repeat(insert, Math.Min(DefaultRowsPerCommand, count - done)));
                await command.ExecuteNonQueryAsync(cancellationToken);
            }
        }

        //This builder, when the BulkInsert the interface calls is the one of this class: the library
        //then calls BulkInsertInto, with what the interface cannot carry (a table, items it has not
        //read). A class that implements the interface again is called through it.
        internal static RelationalCommandBuilder? BulkInsertingAsHere<TIn>(ICommandBuilder commandBuilder)
        {
            if (commandBuilder is not RelationalCommandBuilder relational)
                return null;

            Func<DbConnection, IEnumerable<TIn>, DatabaseOptions, CancellationToken, DbTransaction?, Task> bulkInsert = commandBuilder.BulkInsert;
            return bulkInsert.Method.DeclaringType == typeof(RelationalCommandBuilder) ? relational : null;
        }

        /// <summary>
        ///     Writes the rows to the table with the provider's fastest path: <c>SqlBulkCopy</c> on
        ///     SQL Server, binary <c>COPY</c> on PostgreSQL, <c>MySqlBulkCopy</c> or batched multi-row
        ///     <c>INSERT</c> on MySQL.
        ///
        ///     <para>
        ///     Cast <see cref="BulkWrite.Connection"/> and <see cref="BulkWrite.Transaction"/> to the
        ///     provider's types and throw a <see cref="DatabaseException"/> naming the type received
        ///     when the connection is of the wrong kind. <see cref="BulkWrite.Rows"/> gives the values
        ///     already prepared, one column per entry of <see cref="BulkWrite.Columns"/>, in the same
        ///     order; a reader without rows means there is nothing to write. Read it once, row by
        ///     row: a provider that collects the rows first keeps the whole batch in memory.
        ///     </para>
        ///
        ///     <para>
        ///     All the rows are written or none is. A source that fails does so while the rows are
        ///     being read, after others may have been sent: the write must then be abandoned or
        ///     rolled back, and the connection left usable.
        ///     </para>
        /// </summary>
        /// <param name="write">The connection, the table, the columns, the rows and the timeout.</param>
        /// <param name="cancellationToken">Cancellation of the write.</param>
        protected abstract Task WriteBulkAsync(BulkWrite write, CancellationToken cancellationToken);

        #endregion

        #region IDatabaseFormatter

        /// <summary>
        ///     Quotes one identifier (a table, schema or column name) so it is safe as a name and
        ///     case-sensitive where the server allows. SQL Server returns <c>[name]</c>, MySQL
        ///     <c>`name`</c> and PostgreSQL <c>"name"</c>; the latter two double an embedded quote.
        /// </summary>
        protected abstract string QuoteIdentifier(string name);

        /// <summary>
        ///     The table name quoted by <see cref="QuoteIdentifier"/>, prefixed by the quoted schema
        ///     and a dot when there is one.
        /// </summary>
        public virtual string FormatTableName(string table, string? schema = null)
        {
            if (schema is null)
                return QuoteIdentifier(table);
            return $"{QuoteIdentifier(schema)}.{QuoteIdentifier(table)}";
        }

        /// <summary>
        ///     The column name quoted by <see cref="QuoteIdentifier"/>.
        /// </summary>
        public virtual string FormatColumnName(string name)
            => QuoteIdentifier(name);

        /// <summary>
        ///     The parameter marker for a name: <c>@name</c>, which all three known providers use.
        /// </summary>
        public virtual string FormatParameterName(string name)
            => "@" + name;

        /// <summary>
        ///     Whether <paramref name="name"/> can be the name of a parameter as it is, without the
        ///     marker <see cref="FormatParameterName"/> adds. A column whose name cannot is written
        ///     and bound under another one, <see cref="ColumnDescriptor.ParameterName"/>. Asked once
        ///     per column, when a type is described. This implementation accepts what at least one
        ///     of the drivers of the library reads: a provider says what its own refuses.
        /// </summary>
        protected virtual bool IsParameterName(string name)
            => ParameterNaming.IsReadByAKnownDriver(name);

        /// <summary>
        ///     How the driver compares the names of parameters: no two columns of a type are given
        ///     names it takes for one. Without regard to case here.
        /// </summary>
        protected virtual StringComparer ParameterNameComparer => StringComparer.OrdinalIgnoreCase;

        internal void NameParameters(IReadOnlyList<ColumnDescriptor> columns)
            => ParameterNaming.Assign(columns, IsParameterName, ParameterNameComparer);

        /// <summary>
        ///     The column type for a property, then <c>DEFAULT x</c> when the column declares one.
        ///
        ///     <para>
        ///     In order: an explicit <c>TypeName</c> wins; a <c>Json</c> column takes
        ///     <see cref="GetJsonColumnType"/>; when the database has a type mapper of its own (see
        ///     <see cref="CreateTypeMapper"/> and <c>UseTypeMapper</c>), its answer is final;
        ///     otherwise what the column's type handler returns from <c>GetColumnType</c>, else
        ///     <c>Nullable&lt;T&gt;</c> is unwrapped from the stored type and <see cref="MapClrType"/>
        ///     decides. No answer is a <see cref="DatabaseException"/> asking for a <c>TypeName</c>:
        ///     there is deliberately no silent fallback type.
        ///     </para>
        /// </summary>
        public virtual string GetColumnDataType(ColumnDescriptor column)
        {
            string propertyTypeDesc;

            if (!string.IsNullOrEmpty(column.TypeName))
                propertyTypeDesc = column.TypeName;
            //The 6.7 signature takes an attribute: it is given the settings the column carries.
            else if (column.Json)
                propertyTypeDesc = GetJsonColumnType(column.ResolvedAttribute);
            else if (column.MappedType is { } mapped)
                propertyTypeDesc = mapped.ForCreateTable() is { Length: > 0 } answered
                    ? answered
                    : throw NoColumnType(column, "return one from GetColumnType on the type mapper of the database");
            else if (column.DeclaredType is { Length: > 0 } declared)
                propertyTypeDesc = declared;
            else
            {
                //No silent fallback. A varchar(MAX) default is how a Guid came to be stored as
                //text without anyone noticing, and how every nullable column did the same. A type
                //nobody mapped is a failure at schema creation, which is the cheapest moment to
                //find it; TypeName remains the way to say what the column should be.
                propertyTypeDesc = MapClrType(Unwrapped(column), column)
                    ?? throw NoColumnType(column, column.TypeHandler is null ? "register a handler for the type with AddTypeHandler" : "return one from GetColumnType on its type handler");
            }

            if (!string.IsNullOrEmpty(column.Default))
                propertyTypeDesc += $" DEFAULT {column.Default}";

            return propertyTypeDesc;
        }

        //Nullable<T> is not the type it wraps, so every nullable value type used to miss every
        //branch of the type map and land on the varchar(MAX) default: an ordinary "int?" column was
        //created as text. Unwrap first, once. See issue #27.
        private static Type Unwrapped(ColumnDescriptor column)
            => Nullable.GetUnderlyingType(column.StoredType) ?? column.StoredType;

        private static DatabaseException NoColumnType(ColumnDescriptor column, string otherwise)
            => new($"No column type for '{Unwrapped(column).Name}' on '{column.Name}'. Declare one with [Column(TypeName = \"...\")], or {otherwise}.");

        /// <summary>
        ///     The column type for a CLR type, or <c>null</c> when the provider has none (the caller
        ///     then throws a <see cref="DatabaseException"/> asking for a <c>TypeName</c>).
        ///
        ///     <para>
        ///     <paramref name="type"/> is already unwrapped from <c>Nullable&lt;T&gt;</c>, and may be
        ///     an enum. Cover: enum, bool, byte, short, int, long, double, float, decimal (through
        ///     <see cref="FormatDecimal"/>), Guid, string, byte[], DateTimeOffset, DateTime,
        ///     DateOnly, TimeOnly, TimeSpan and char. Examples for <c>int</c>: SQL Server <c>int</c>,
        ///     MySQL <c>int</c>, PostgreSQL <c>integer</c>; for <c>string</c> without a length: SQL
        ///     Server <c>varchar(max)</c>, MySQL <c>longtext</c>, PostgreSQL <c>text</c>.
        ///     </para>
        /// </summary>
        /// <param name="type">The property type with <c>Nullable&lt;T&gt;</c> removed.</param>
        /// <param name="column">The column, for its <c>Length</c> and <c>Decimals</c>.</param>
        protected abstract string? MapClrType(Type type, ColumnDescriptor column);

        /// <summary>
        ///     The column type of a property marked <c>Json</c>. SQL Server: <c>varchar(max)</c>
        ///     (<c>varchar(n)</c> with a length); MySQL: <c>json</c>; PostgreSQL: <c>jsonb</c>, each
        ///     <c>varchar(n)</c> when the attribute gives a <c>Length</c>.
        /// </summary>
        /// <param name="attribute">The column attribute, for its <c>Length</c>.</param>
        protected abstract string GetJsonColumnType(ColumnAttribute attribute);

        /// <summary>
        ///     <c>typeName(Length,Decimals)</c>, for a provider's <see cref="MapClrType"/>. A decimal
        ///     needs its precision declared: without <c>Length</c> the column would be a bare
        ///     <c>decimal</c>, which SQL Server reads as <c>decimal(18,0)</c> — an amount of 12.34
        ///     stored as 12, rounded on the way in with nothing to say so. Refusing is louder than
        ///     guessing a precision the caller did not choose. See issue #27.
        /// </summary>
        /// <param name="attribute">The column attribute holding <c>Length</c> (precision) and <c>Decimals</c> (scale).</param>
        /// <param name="typeName">The decimal type's name: <c>decimal</c> (SQL Server, MySQL) or <c>numeric</c> (PostgreSQL).</param>
        /// <exception cref="DatabaseException">The attribute has no <c>Length</c>.</exception>
        protected static string FormatDecimal(ColumnAttribute attribute, string typeName = "decimal")
        {
            if (attribute.Length <= 0)
                throw new DatabaseException("A decimal column needs its precision: [Column(Length = 18, Decimals = 2)].");

            return $"{typeName}({attribute.Length},{attribute.Decimals})";
        }

        /// <summary>
        ///     What follows the data type of a key column in <c>CREATE TABLE</c>, by its
        ///     <see cref="ColumnDescriptor.KeySource"/>. A key the server supplies gets
        ///     <see cref="GuidKeyDeclaration"/> when it is stored as a Guid or a string, a default the
        ///     server fills in, and <see cref="IdentityKeyDeclaration"/> otherwise. Any other
        ///     <c>int</c>, <c>long</c>, string or Guid key gets <c>" NOT NULL"</c> (its primary-key
        ///     constraint is a separate line), and a key of any other type is a
        ///     <see cref="DatabaseException"/>.
        ///
        ///     <para>
        ///     Appended after the data type <see cref="GetColumnDataType"/> already wrote, so it must
        ///     not repeat it.
        ///     </para>
        /// </summary>
        public virtual string GetColumnKeyType(ColumnDescriptor column)
        {
            //Appended after the data type GetColumnDataType already wrote, so it must not repeat it:
            //the Guid branch used to add a second UNIQUEIDENTIFIER. A long key was refused outright,
            //although INSERT already left it out as an identity.
            var type = column.StoredType;

            //A number is an identity; a Guid or a string (IsServerSuppliedType) takes a default.
            if (column.KeySource == KeySource.Server)
                return KeyRules.IsDeclaredWithColumnDefault(column) ? GuidKeyDeclaration : IdentityKeyDeclaration;

            //Any other key is sent by the caller or generated by the application: plain, with the
            //primary-key constraint as a separate line.
            if (type == Types.TypeInt || type == Types.TypeLong || type == Types.TypeString || type == Types.TypeGuid)
                return " NOT NULL";

            throw new DatabaseException($"Unsupported key type '{type.Name}'");
        }

        /// <summary>
        ///     The declaration that makes a key the server numbers an auto-incremented primary key,
        ///     with a leading space: an <c>int</c> or <c>long</c> key, and any other the server
        ///     supplies (<see cref="IsServerSuppliedType"/>) that is not stored as a Guid or a string. SQL Server: <c> IDENTITY(1,1) PRIMARY KEY</c>;
        ///     MySQL: <c> AUTO_INCREMENT PRIMARY KEY</c>; PostgreSQL:
        ///     <c> GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY</c> (<c>BY DEFAULT</c>, not
        ///     <c>ALWAYS</c>, so an explicit value is still accepted).
        /// </summary>
        protected abstract string IdentityKeyDeclaration { get; }

        /// <summary>
        ///     The declaration that makes a <c>Guid</c> key (or a string key, for a provider whose
        ///     <see cref="IsServerSuppliedType"/> adds it) a primary key the server fills in, with a
        ///     leading space. SQL Server: <c> DEFAULT NEWID() PRIMARY KEY</c>; MySQL:
        ///     <c> DEFAULT (UUID()) PRIMARY KEY</c>; PostgreSQL:
        ///     <c> DEFAULT gen_random_uuid() PRIMARY KEY</c>.
        /// </summary>
        protected abstract string GuidKeyDeclaration { get; }

        #endregion

        private sealed class BuiltInTypeMapper(RelationalCommandBuilder owner) : TypeMapper
        {
            public override TypeHandler? GetHandler(ColumnDescriptor column)
                => owner.TypeHandlers?.Find(column.Property.PropertyType);

            public override string? GetColumnType(ColumnDescriptor column)
            {
                if (column.TypeHandler?.ColumnTypeOf(column) is { Length: > 0 } declared)
                    return declared;

                var type = owner.MapClrType(Unwrapped(column), column);
                if (column.MappedType is { } mapped)
                    mapped.ProviderType = type;

                return type;
            }
        }
    }
}
