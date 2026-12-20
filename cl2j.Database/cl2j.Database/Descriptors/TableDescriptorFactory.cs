using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Configuration;
using cl2j.Database.DataAnnotations;
using cl2j.Database.Exceptions;
using cl2j.Database.Helpers;
using cl2j.Database.Keys;
using cl2j.Database.TypeHandlers;

namespace cl2j.Database.Descriptors
{
    public static class TableDescriptorFactory
    {
        private static readonly ColumnAttribute DefaultColumnAttribute = new();

        /// <summary>
        ///     Keyed on the formatter as well as the type, because the formatter decides every
        ///     quoted name in the descriptor. Keyed on the type alone, two providers with different
        ///     quoting would have shared one descriptor: whichever ran first would decide
        ///     <c>NameFormatted</c> for both, and the second would emit the first one's SQL. Not
        ///     reachable while only one provider exists, and wrong SQL rather than an error on the
        ///     day a second one is added. See issue #29.
        ///
        ///     <para>
        ///     The formatter is held weakly: it is the command builder of a database, and one the
        ///     application drops is collected, with its descriptors. See issue #201.
        ///     </para>
        /// </summary>
        private static readonly ConditionalWeakTable<IDatabaseFormatter, ConcurrentDictionary<Type, TableDescriptor>> TableDescriptors = new();

        public static TableDescriptor Create(Type type, IDatabaseFormatter formatter)
        {
            //The lambda overload, not the value one. C# evaluates arguments before the call, so
            //passing InternalCreate(...) directly ran the reflection on every invocation and threw
            //the result away whenever an entry already existed — 12 µs a call against 0.003 µs for
            //a lookup that hits. The dictionary was preventing a duplicate being stored, not the
            //work it exists to avoid.
            return TableDescriptors.GetValue(formatter, static _ => new())
                .GetOrAdd(type, static (key, asking) => InternalCreate(key, asking), formatter);
        }

        //The one place the handler of a column is chosen, and with it the type the column stores. A
        //Json column is stored as its serialized text, whatever its type.
        private static void MapType(ColumnDescriptor column, IDatabaseFormatter formatter)
        {
            if (column.Json)
                return;

            if ((formatter as RelationalCommandBuilder)?.CustomTypeMapper is not { } mapper)
            {
                column.TypeHandler = formatter.TypeHandlers?.Find(column.Property.PropertyType);
                return;
            }

            if (mapper.GetHandler(column) is { } handler)
            {
                EnsureServes(handler, column.Property);
                column.TypeHandler = handler;
            }

            column.MappedType = new MappedColumnType(mapper, column);
        }

        private static void EnsureServes(TypeHandler handler, PropertyInfo property)
        {
            var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            var name = $"{property.ReflectedType!.Name}.{property.Name}";
            if (handler.ClrType != type)
                throw new DatabaseException($"The type mapper gave {name}, a '{type.Name}', the handler '{handler.GetType().Name}' of '{handler.ClrType.Name}'.");
            if (Nullable.GetUnderlyingType(handler.StoredType) is not null)
                throw new DatabaseException($"The type mapper gave {name} the handler '{handler.GetType().Name}', which stores a Nullable<>. A nullable property is served by a handler of the types it wraps.");
        }

        private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;

        private static string NameOf(PropertyInfo property) => $"{property.ReflectedType!.Name}.{property.Name}";

        /// <summary>
        ///     The one place the source and the generator of a key are decided, from what the key
        ///     declares (<c>IsKey</c>, <c>KeySource</c>, <c>KeyGenerator</c>). Every decision about a key
        ///     is read from what this sets.
        ///
        ///     <para>
        ///     A plain key (<c>IsKey</c>, the <c>Id</c> convention) comes from the server when it
        ///     is a single key of a type the server supplies (by default <c>int</c>, <c>long</c> or
        ///     <c>Guid</c>, see <c>RelationalCommandBuilder.IsServerSuppliedType</c>), else from the
        ///     caller. A key that names a generator is generated, unless it is declared supplied by
        ///     the caller. Each part of a composite key resolves on its own, and none comes from the
        ///     server.
        ///     </para>
        ///
        ///     <para>
        ///     A key configured in code is read from the same attribute: the code's declaration has
        ///     replaced the attribute's there (<see cref="ColumnConfiguration.Over"/>). Only its
        ///     generator comes from <paramref name="code"/>: given as it is, or resolved from the
        ///     service provider of the database when the database was created. A generator an
        ///     attribute names is made with its parameterless constructor, once per database.
        ///     </para>
        /// </summary>
        /// <exception cref="DatabaseException">The declaration cannot be served.</exception>
        private static void ResolveKey(ColumnDescriptor column, bool composite, IDatabaseFormatter formatter, ColumnConfiguration? code)
        {
            var attribute = column.ColumnAttribute;
            var name = NameOf(column.Property);
            var prefixed = PrefixedGenerator(attribute, name);

            switch (attribute.KeySource)
            {
                case KeySource.Default when attribute.KeyGenerator is null && prefixed is null:
                    column.KeySource = !composite && IsServerType(column, formatter) ? KeySource.Server : KeySource.Caller;
                    break;

                case KeySource.Default:
                case KeySource.Generator:
                    column.KeySource = KeySource.Generator;
                    column.KeyGenerator = prefixed is not null
                        ? Serve(prefixed, typeof(PrefixedStringKeyGenerator), column)
                        : CreateGenerator(attribute.KeyGenerator ?? throw new DatabaseException($"{name}: KeySource = Generator needs a KeyGenerator or a KeyPrefix."), column, formatter, code);
                    break;

                case KeySource.Caller:
                    column.KeySource = KeySource.Caller;
                    column.KeyGenerator = prefixed is not null
                        ? Serve(prefixed, typeof(PrefixedStringKeyGenerator), column)
                        : attribute.KeyGenerator is null ? null : CreateGenerator(attribute.KeyGenerator, column, formatter, code);
                    break;

                case KeySource.Server:
                    if (composite)
                        throw new DatabaseException($"{name}: the server supplies the only key of a table, and this one is part of a composite key.");
                    if (!IsServerType(column, formatter))
                        throw new DatabaseException($"{name}: the server does not supply a key stored as a '{column.StoredType.Name}': it supplies a single int, long or Guid key, unless the provider says otherwise.");
                    if (attribute.KeyGenerator is not null)
                        throw new DatabaseException($"{name}: a key the server supplies takes no KeyGenerator.");
                    column.KeySource = KeySource.Server;
                    break;

                default:
                    throw new DatabaseException($"{name}: {(int)attribute.KeySource} is not a KeySource.");
            }
        }

        //What the server can fill in, by the type the column stores: what the command builder says.
        private static bool IsServerType(ColumnDescriptor column, IDatabaseFormatter formatter)
            => formatter is RelationalCommandBuilder builder
                ? builder.ServerSupplies(column.StoredType)
                : KeyRules.IsServerSuppliedByDefault(column.StoredType);

        //The generator code gave, as it is, or the one the database resolved, when it was created,
        //for the type code named. Else, for a type an attribute named, the instance the database
        //holds of it, made with its parameterless constructor: never taken from a service provider.
        private static IKeyGenerator CreateGenerator(Type type, ColumnDescriptor column, IDatabaseFormatter formatter, ColumnConfiguration? code)
        {
            var name = NameOf(column.Property);
            if (!typeof(IKeyGenerator).IsAssignableFrom(type))
                throw new DatabaseException($"{name}: the KeyGenerator '{type.Name}' is not an {nameof(IKeyGenerator)}.");

            var generator = code?.KeyGeneratorType is not null
                //A configuration only reaches a command builder that WithMapping gave it, with the
                //generators it names.
                ? code.KeyGenerator ?? ((RelationalCommandBuilder)formatter).ConfiguredKeyGenerators![type]
                : AttributeGenerator(type, formatter, name);

            return Serve(generator, type, column);
        }

        //The generator the attribute's KeyPrefix and KeyOrdering declare, null when it declares none.
        //What cannot go with a prefix, or an ordering without one, is refused here.
        private static PrefixedStringKeyGenerator? PrefixedGenerator(ColumnAttribute attribute, string name)
        {
            if (attribute.KeyPrefix is null)
                return attribute.KeyOrdering == KeyOrdering.TimeOrdered
                    ? null
                    : throw new DatabaseException($"{name}: KeyOrdering says how the digits after a KeyPrefix are made, and there is no KeyPrefix.");
            if (attribute.KeyGenerator is not null)
                throw new DatabaseException($"{name}: KeyPrefix and KeyGenerator both say what makes the key: declare one.");
            if (attribute.KeySource == KeySource.Server)
                throw new DatabaseException($"{name}: a key the server supplies takes no KeyPrefix.");
            if (!Enum.IsDefined(attribute.KeyOrdering))
                throw new DatabaseException($"{name}: {(int)attribute.KeyOrdering} is not a KeyOrdering.");

            return new PrefixedStringKeyGenerator(attribute.KeyPrefix, attribute.KeyOrdering);
        }

        //A generator the column can use: it makes the type of the property, or the one its handler
        //stores, and a prefixed key fits the length of the column, whoever declared it.
        private static IKeyGenerator Serve(IKeyGenerator generator, Type type, ColumnDescriptor column)
        {
            var name = NameOf(column.Property);
            var property = Nullable.GetUnderlyingType(column.Property.PropertyType) ?? column.Property.PropertyType;
            if (generator.KeyType != property && generator.KeyType != column.TypeHandler?.StoredType)
                throw new DatabaseException($"{name}: the KeyGenerator '{type.Name}' makes a '{generator.KeyType.Name}', which is neither a '{property.Name}' nor what a type handler stores one as.");

            if (generator is PrefixedStringKeyGenerator prefixed && column.Length > 0 && prefixed.KeyLength > column.Length)
                throw new DatabaseException($"{name}: a key of the prefix '{prefixed.Prefix}' and 32 digits is {prefixed.KeyLength} characters, which does not fit the Length of {column.Length}. Raise the Length, or shorten the prefix.");

            return generator;
        }

        //One instance of the type per command builder, whatever the entity: two could hand out the
        //same key twice. A formatter that is not a command builder has nowhere to keep one.
        private static IKeyGenerator AttributeGenerator(Type type, IDatabaseFormatter formatter, string name)
        {
            var constructor = type.GetConstructor(Type.EmptyTypes)
                ?? throw new DatabaseException($"{name}: the KeyGenerator '{type.Name}' has no public parameterless constructor, which a generator named on [Column] is made with. Give it one, or name it in code with Entity<T>().Key(...).Generated<TGenerator>() to resolve it from the service provider of the database.");

            IKeyGenerator Make() => (IKeyGenerator)constructor.Invoke(null);
            return formatter is RelationalCommandBuilder builder ? builder.AttributeKeyGenerator(type, Make) : Make();
        }

        //A type whose [Table] names nothing is named by the convention. An anonymous type is a
        //filter object, never a table: a rule written for entities need not expect one.
        private static bool NamesItsTable(Type type)
            => string.IsNullOrEmpty(type.GetAttribute<TableAttribute>()?.Name) && !IsAnonymous(type);

        private static bool IsAnonymous(Type type) => type.IsDefined(typeof(CompilerGeneratedAttribute), false);

        private static bool IsKeyByConvention(Func<PropertyInfo, bool> rule, PropertyInfo property)
        {
            try
            {
                return rule(property);
            }
            catch (Exception exception)
            {
                throw new DatabaseException($"{NameOf(property)}: the key convention failed: {exception.Message}", exception);
            }
        }

        private static string NameByConvention<T>(Func<T, string> rule, T subject, string named)
        {
            string name;
            try
            {
                name = rule(subject);
            }
            catch (Exception exception)
            {
                throw new DatabaseException($"{named}: the naming convention failed: {exception.Message}", exception);
            }

            return string.IsNullOrWhiteSpace(name)
                ? throw new DatabaseException($"{named}: the naming convention gave no name.")
                : name;
        }

        private static bool NeedsALength(ColumnDescriptor column)
            => !column.Json && column.TypeName is null && column.Length == 0 && column.StoredType == Types.TypeString;

        //A copy that carries what a convention gave, for a hook that reads the attribute: the one of
        //the property, or the shared default, is left as it is.
        private static ColumnAttribute Conventional(ColumnAttribute attribute, string name, int length) => new()
        {
            Name = name,
            TypeName = attribute.TypeName,
            Length = length,
            Decimals = attribute.Decimals,
            Required = attribute.Required,
            Json = attribute.Json,
            Default = attribute.Default,
            IsKey = attribute.IsKey,
            KeySource = attribute.KeySource,
            KeyGenerator = attribute.KeyGenerator,
            KeyPrefix = attribute.KeyPrefix,
            KeyOrdering = attribute.KeyOrdering
        };

        private static TableDescriptor InternalCreate(Type type, IDatabaseFormatter formatter)
        {
            //What Entity<T> recorded for the type on this database: merged over the attributes, one
            //setting at a time, before anything is derived from them.
            var configuration = (formatter as RelationalCommandBuilder)?.ConfigurationOf(type);
            var properties = configuration is null
                ? type.GetTableProperties()
                : type.GetProperties().Where(p => p.CanRead && (configuration.Find(p.Name)?.Included ?? !p.HasAttribute<IgnoreAttribute>()));

            var conventions = (formatter as RelationalCommandBuilder)?.Conventions;
            var changedByConvention = false;

            var columnsDescriptors = new List<ColumnDescriptor>();
            foreach (var property in properties)
            {
                var code = configuration?.Find(property.Name);
                var attribute = property.GetAttribute<ColumnAttribute>() ?? DefaultColumnAttribute;
                if (code is not null)
                    attribute = code.Over(attribute);
                var columnName = code?.Name ?? property.GetColumnName();
                var namedByConvention = false;
                //The merged attribute carries the name the code or the property gives; without one, the
                //convention of the database names the column.
                if (conventions?.ColumnName is { } columnRule && string.IsNullOrEmpty(attribute.Name))
                {
                    columnName = NameByConvention(columnRule, property, NameOf(property));
                    attribute = Conventional(attribute, columnName, attribute.Length);
                    namedByConvention = columnName != property.Name;
                    changedByConvention |= namedByConvention;
                }

                var foreignKey = property.GetAttribute<ForeignKeyAttribute>();
                columnsDescriptors.Add(new ColumnDescriptor
                {
                    Name = columnName,
                    NameFormatted = formatter.FormatColumnName(columnName),
                    Property = property,
                    NamedByConvention = namedByConvention,
                    ColumnAttribute = attribute,
                    //null is "not set": the attribute's empty default does not say anything.
                    TypeName = NullIfEmpty(attribute.TypeName),
                    Length = attribute.Length,
                    Decimals = attribute.Decimals,
                    Required = attribute.Required,
                    Json = attribute.Json,
                    Default = NullIfEmpty(attribute.Default),
                    ForeignKey = code?.ForeignKey ?? (foreignKey is null ? null : new ColumnForeignKey(foreignKey.Name, foreignKey.ReferenceTable, foreignKey.ReferenceField, foreignKey.ReferenceSchema)),
                    ForeignKeyNamedInCode = code?.ForeignKey is not null,
                    IsKey = attribute.IsKey || attribute.KeySource != KeySource.Default || attribute.KeyGenerator is not null || attribute.KeyPrefix is not null
                });
            }

            //Before the types, so that a type mapper sees the name a column is bound under.
            if (formatter is RelationalCommandBuilder builder)
                builder.NameParameters(columnsDescriptors);
            else
                ParameterNaming.Assign(columnsDescriptors, ParameterNaming.IsReadByAKnownDriver, StringComparer.OrdinalIgnoreCase);

            var tableMetaData = type.GetTableMetaData();
            //A type that declares no key takes the one of the database's key convention, else the
            //column named Id. The Id rule reads the name before any naming convention, so renaming Id
            //does not drop the key.
            var keys = columnsDescriptors.GetKeys(undeclared =>
            {
                var byId = undeclared.Where(c => (configuration?.Find(c.Property.Name)?.Name ?? c.Property.GetColumnName()) == "Id").Take(1);
                if (conventions?.Key is not { } keyRule || IsAnonymous(type))
                    return byId;

                var matched = undeclared.Where(c => IsKeyByConvention(keyRule, c.Property)).ToList();
                //Other keys than the Id rule gives change which columns are read without a NULL check.
                changedByConvention |= !matched.SequenceEqual(byId);
                return matched;
            });

            //Several key columns make one composite primary key, and none of them can be generated
            //by the server. The statements ask the column, which does not know its table.
            if (keys.Count > 1)
            {
                foreach (var key in keys)
                    key.BelongsToACompositeKey();
            }

            //Last, so that a type mapper sees the whole column, its key included.
            foreach (var column in columnsDescriptors)
            {
                MapType(column, formatter);
                //After the handler: the length is the one of a column stored as a string. A length given
                //in code stands, 0 ("none") included.
                if (conventions?.DefaultStringLength is { } length && NeedsALength(column) && configuration?.Find(column.Property.Name)?.Length is null)
                {
                    column.Length = length;
                    column.Redeclare(Conventional(column.ColumnAttribute, column.ColumnAttribute.Name, length));
                }
            }

            //After the types: a key's source depends on the type it is stored as, and its generator
            //may make that type.
            foreach (var key in keys)
                ResolveKey(key, keys.Count > 1, formatter, configuration?.Find(key.Property.Name));

            //Nothing writes to an attribute from here on, and the descriptor is shared once cached:
            //freezing it here, once per table, is the whole cost (issue #231). The attribute of a
            //property is a new object on every read, so the property's own is never touched; the
            //shared default is frozen as it is.
            foreach (var column in columnsDescriptors)
                column.ColumnAttribute.Freeze();

            //MapTable and a table given in code replace both parts: a mapping without a schema does
            //not keep the type's. The two are never given for the same type and database.
            var given = (formatter as RelationalCommandBuilder)?.MappedTable(type) ?? configuration?.Table;
            var ownName = tableMetaData.Table;
            if (given is null && conventions?.TableName is { } tableRule && NamesItsTable(type))
                ownName = NameByConvention(tableRule, type, type.Name);
            var table = given ?? new TableName(ownName, tableMetaData.Schema);

            var tableDescriptor = new TableDescriptor
            {
                Name = table.Name,
                NameFormatted = formatter.FormatTableName(table.Name, table.Schema),
                Schema = table.Schema,
                //The type's own table, whichever one the database gives it: a table given in code is
                //another one, as a mapped table is, so the foreign keys of its attributes are renamed
                //there and two databases on one server can each have one.
                DeclaredName = ownName,
                Keys = keys.AsReadOnly(),
                Columns = columnsDescriptors.AsReadOnly(),
                IsConfiguredInCode = configuration is not null,
                IsChangedByConvention = changedByConvention
            };
            return tableDescriptor;
        }
    }
}
