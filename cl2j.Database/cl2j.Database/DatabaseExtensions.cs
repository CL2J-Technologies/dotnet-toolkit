using System.Runtime.CompilerServices;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Configuration;
using cl2j.Database.Databases;
using cl2j.Database.Descriptors;
using cl2j.Database.Exceptions;
using cl2j.Database.Helpers;
using cl2j.Database.Keys;
using cl2j.Database.TypeHandlers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace cl2j.Database
{
    public static class DatabaseExtensions
    {
        public static IServiceCollection AddDatabase(this IServiceCollection services, Action<DatabaseOptions>? databaseOptions = null, Action<IServiceCollection>? register = null)
        {
            if (databaseOptions is null)
                services.AddOptions<DatabaseOptions>();
            else
                services.Configure(databaseOptions);

            register?.Invoke(services);

            return services;
        }

        /// <summary>
        ///     Registers one database for a provider package: its <see cref="ICommandBuilder"/>, its
        ///     <see cref="DatabaseOptions"/> (validated when the host starts) and the
        ///     <see cref="IDatabase"/> built from them. The provider packages call this from
        ///     <c>AddSqlServerDatabase</c> and its siblings; call it directly only to plug in a
        ///     provider of your own.
        /// </summary>
        /// <param name="services">The service collection.</param>
        /// <param name="name">
        ///     <c>null</c> for the default database: <see cref="IDatabase"/> and <see cref="ICommandBuilder"/>
        ///     are registered as plain services and the options as the unnamed <see cref="DatabaseOptions"/>.
        ///     Any other name registers the same three as keyed services and named options, so that
        ///     several databases coexist in one container.
        /// </param>
        /// <param name="configure">Sets the options. <see cref="DatabaseOptions.ConnectionString"/> is required.</param>
        /// <param name="commandBuilderFactory">
        ///     Creates the provider's command builder, once. It must return a new builder for each
        ///     database: resolving a database whose factory returns the <see cref="RelationalCommandBuilder"/>
        ///     of another throws an <see cref="InvalidOperationException"/>.
        /// </param>
        /// <param name="databaseFactory">Creates the provider's database from its options, command builder and logger.</param>
        /// <returns>A builder to continue configuring this database.</returns>
        /// <exception cref="InvalidOperationException">A database with the same name is already registered.</exception>
        //The priority keeps a bare null for the factory, which both forms could take, meaning this one.
        [OverloadResolutionPriority(1)]
        public static IDatabaseBuilder AddDatabaseProvider(
            this IServiceCollection services,
            string? name,
            Action<DatabaseOptions> configure,
            Func<ICommandBuilder> commandBuilderFactory,
            Func<DatabaseOptions, ICommandBuilder, ILogger, IDatabase> databaseFactory)
        {
            ArgumentNullException.ThrowIfNull(commandBuilderFactory);
            return services.AddDatabaseProvider(name, configure, _ => commandBuilderFactory(), databaseFactory);
        }

        /// <summary>
        ///     <see cref="AddDatabaseProvider(IServiceCollection, string?, Action{DatabaseOptions}, Func{ICommandBuilder}, Func{DatabaseOptions, ICommandBuilder, ILogger, IDatabase})"/>
        ///     for a command builder that is made from the services of the application.
        /// </summary>
        /// <param name="services">The service collection.</param>
        /// <param name="name"><c>null</c> for the default database, else the name of this one.</param>
        /// <param name="configure">Sets the options. <see cref="DatabaseOptions.ConnectionString"/> is required.</param>
        /// <param name="commandBuilderFactory">
        ///     Creates the provider's command builder, once, from the service provider. It must return a
        ///     new builder for each database: one carries the table mappings, handlers, type mappers and
        ///     entity configurations of one database, and the descriptors made with it are kept for the
        ///     life of the process. Resolving a database whose factory returns the
        ///     <see cref="RelationalCommandBuilder"/> of another throws an <see cref="InvalidOperationException"/>.
        /// </param>
        /// <param name="databaseFactory">Creates the provider's database from its options, command builder and logger.</param>
        /// <returns>A builder to continue configuring this database.</returns>
        /// <exception cref="InvalidOperationException">A database with the same name is already registered.</exception>
        public static IDatabaseBuilder AddDatabaseProvider(
            this IServiceCollection services,
            string? name,
            Action<DatabaseOptions> configure,
            Func<IServiceProvider, ICommandBuilder> commandBuilderFactory,
            Func<DatabaseOptions, ICommandBuilder, ILogger, IDatabase> databaseFactory)
        {
            ArgumentNullException.ThrowIfNull(services);
            ArgumentNullException.ThrowIfNull(configure);
            ArgumentNullException.ThrowIfNull(commandBuilderFactory);
            ArgumentNullException.ThrowIfNull(databaseFactory);
            if (name is not null)
                ArgumentException.ThrowIfNullOrWhiteSpace(name);

            if (services.Any(d => d.ServiceType == typeof(DatabaseRegistration) && ((DatabaseRegistration)d.ImplementationInstance!).Name == name))
            {
                throw new InvalidOperationException(name is null
                    ? "A default database is already registered. Give each additional database a name, or register only one without."
                    : $"A database named '{name}' is already registered.");
            }

            var registration = new DatabaseRegistration(name);
            services.AddSingleton(registration);
            services.AddLogging();

            var optionsName = name ?? Options.DefaultName;
            services.AddOptions<DatabaseOptions>(optionsName).Configure(configure).ValidateOnStart();
            services.AddSingleton<IValidateOptions<DatabaseOptions>>(new DatabaseOptionsValidator(optionsName));

            //Claimed before anything is put on it, and whether or not this database has something to put.
            ICommandBuilder CreateCommandBuilder(IServiceProvider provider) => WithMapping(
                Claimed(commandBuilderFactory(provider) ?? throw new DatabaseException($"The command builder factory of {Describe(name)} returned null."), registration),
                provider,
                name,
                provider.GetServices<TableMapRegistration>().Where(r => r.Name == name).ToDictionary(r => r.Type, r => r.Table),
                [.. provider.GetServices<TypeHandlerRegistration>().Where(r => r.Name == name).Select(r => r.Handler)],
                [.. provider.GetServices<TypeMapperRegistration>().Where(r => r.Name == name).Select(r => r.Mapper)],
                [.. provider.GetServices<EntityConfigurationRegistration>().Where(r => r.Name == name).Select(r => r.Configuration)],
                provider.GetServices<ConventionsRegistration>().FirstOrDefault(r => r.Name == name)?.Conventions);

            ICommandBuilder ResolveCommandBuilder(IServiceProvider provider) => name is null
                ? provider.GetRequiredService<ICommandBuilder>()
                : provider.GetRequiredKeyedService<ICommandBuilder>(name);

            IDatabase CreateDatabase(IServiceProvider provider)
            {
                var options = provider.GetRequiredService<IOptionsMonitor<DatabaseOptions>>().Get(optionsName);
                return databaseFactory(options, ResolveCommandBuilder(provider), ResolveLogger(provider) ?? NullLogger.Instance);
            }

            if (name is null)
            {
                services.AddSingleton(CreateCommandBuilder);
                services.AddSingleton<IDatabase>(CreateDatabase);
            }
            else
            {
                services.AddKeyedSingleton<ICommandBuilder>(name, (provider, _) => CreateCommandBuilder(provider));
                services.AddKeyedSingleton<IDatabase>(name, (provider, _) => CreateDatabase(provider));
            }

            return new DatabaseBuilder(services, name);
        }

        /// <summary>
        ///     Names the table <typeparamref name="T"/> lives in on this database, in place of the one its
        ///     <c>[Table]</c> or its own name gives. Every operation that names a table follows it; a
        ///     <see cref="DatabaseTable{T}"/> with a name of its own does not.
        /// </summary>
        /// <param name="builder">The builder of the database, as <c>AddSqlServerDatabase</c> and its siblings return it.</param>
        /// <param name="name">The name of the table, as one identifier: a dot is part of it. It is quoted, whatever it holds.</param>
        /// <param name="schema">Its schema; <c>null</c> for the default one of the server. The schema of <c>[Table]</c> is not kept.</param>
        /// <returns>The builder, to configure the database further.</returns>
        /// <remarks>
        ///     <para>
        ///     For <typeparamref name="T"/> itself: a type that derives from it keeps its own table. A
        ///     <c>[ForeignKey]</c> keeps referencing the table its attribute names, and raw SQL is never
        ///     rewritten.
        ///     </para>
        ///     <para>
        ///     The command builder of the database must derive from <see cref="RelationalCommandBuilder"/>,
        ///     as those of the provider packages do: resolving it fails with a
        ///     <see cref="DatabaseException"/> otherwise.
        ///     </para>
        /// </remarks>
        /// <exception cref="ArgumentException">The name is blank, or a schema is given and is blank.</exception>
        /// <exception cref="InvalidOperationException">This database already maps the type.</exception>
        public static IDatabaseBuilder MapTable<T>(this IDatabaseBuilder builder, string name, string? schema = null)
        {
            ArgumentNullException.ThrowIfNull(builder);
            var table = TableName.Create(name, schema);

            if (builder.Services.Any(d => d.ServiceType == typeof(TableMapRegistration)
                    && d.ImplementationInstance is TableMapRegistration registered
                    && registered.Name == builder.Name
                    && registered.Type == typeof(T)))
            {
                var database = builder.Name is null ? "The default database" : $"The database '{builder.Name}'";
                throw new InvalidOperationException($"{database} already maps '{typeof(T).Name}' to a table.");
            }

            builder.Services.AddSingleton(new TableMapRegistration(builder.Name, typeof(T), table));
            return builder;
        }

        /// <summary>
        ///     Describes <typeparamref name="T"/> on this database in code: its table, its keys and the
        ///     settings of its columns, for a class that cannot carry the cl2j attributes or to change
        ///     what they say. Each setting given here wins over the attribute that gives the same one,
        ///     which wins over the default.
        /// </summary>
        /// <typeparam name="T">The entity.</typeparam>
        /// <param name="builder">The builder of the database, as <c>AddSqlServerDatabase</c> and its siblings return it.</param>
        /// <param name="configure">
        ///     Records the settings, run once, now: an expression that does not name a property throws
        ///     here. Several calls for the same type and database add up, and the last one wins for a
        ///     setting.
        /// </param>
        /// <returns>The builder, to configure the database further.</returns>
        /// <remarks>
        ///     <para>
        ///     For this database only, and for <typeparamref name="T"/> itself: a type that derives from
        ///     it is described by its own attributes.
        ///     </para>
        ///     <para>
        ///     The model is checked with the validation of the <see cref="DatabaseOptions"/> of the
        ///     database, which runs when the host starts: the command builder of the database is
        ///     created then, with the descriptor of every configured type. An invalid model, or a table
        ///     named both here and with <see cref="MapTable{T}"/>, stops the host with an
        ///     <see cref="OptionsValidationException"/> whose failures name the type, and the property
        ///     when a column or a key is invalid (a table named twice names the type only).
        ///     Without a host, the same validation runs when the <see cref="IDatabase"/> or its options
        ///     are first resolved; resolving the <see cref="ICommandBuilder"/> itself throws the
        ///     <see cref="DatabaseException"/> or <see cref="InvalidOperationException"/> directly. The
        ///     command builder of the database must derive from <see cref="RelationalCommandBuilder"/>,
        ///     as those of the provider packages do.
        ///     </para>
        ///     <para>
        ///     The reader the source generator wrote for <typeparamref name="T"/> follows its
        ///     attributes. When the code changes what a read maps (a column name, <c>Json</c>,
        ///     <c>Required</c>, a key, an included or ignored property), the type is read on this
        ///     database by the reader built at run time, which costs a little more on small results.
        ///     </para>
        /// </remarks>
        /// <exception cref="ArgumentException">The configuration names something other than a public readable property of <typeparamref name="T"/>, or gives an invalid setting.</exception>
        public static IDatabaseBuilder Entity<T>(this IDatabaseBuilder builder, Action<EntityBuilder<T>> configure) where T : class
        {
            ArgumentNullException.ThrowIfNull(builder);
            ArgumentNullException.ThrowIfNull(configure);

            var registration = builder.Services
                .Where(d => d.ServiceType == typeof(EntityConfigurationRegistration))
                .Select(d => (EntityConfigurationRegistration)d.ImplementationInstance!)
                .FirstOrDefault(r => r.Name == builder.Name && r.Configuration.Type == typeof(T));
            if (registration is null)
            {
                //The first configuration of the database: its model is checked when the host starts.
                if (!builder.Services.Any(d => d.ServiceType == typeof(EntityConfigurationRegistration) && ((EntityConfigurationRegistration)d.ImplementationInstance!).Name == builder.Name))
                {
                    var name = builder.Name;
                    builder.Services.AddSingleton<IValidateOptions<DatabaseOptions>>(provider => new EntityModelValidator(name, provider));
                }

                registration = new EntityConfigurationRegistration(builder.Name, new EntityConfiguration(typeof(T)));
                builder.Services.AddSingleton(registration);
            }

            configure(new EntityBuilder<T>(registration.Configuration));
            return builder;
        }

        /// <summary>
        ///     Sets rules that apply to every class of this database, so that a consistent naming scheme
        ///     or key rule needs nothing per class. What <c>Entity&lt;T&gt;</c>, <c>MapTable</c> or an
        ///     attribute says wins over a rule, and a rule wins over the default.
        /// </summary>
        /// <param name="builder">The builder of the database, as <c>AddSqlServerDatabase</c> and its siblings return it.</param>
        /// <param name="configure">
        ///     Sets the rules, run once, now. Several calls for the same database add up, and the last
        ///     one wins for a setting.
        /// </param>
        /// <returns>The builder, to configure the database further.</returns>
        /// <remarks>
        ///     <para>
        ///     For this database only. A name a rule gives behaves as the same name given by
        ///     <c>[Table]</c> or <c>[Column(Name)]</c>: statements, parameters, reads, bulk insert and
        ///     DDL. A type whose column names a rule changes is read by the reader built at run time.
        ///     </para>
        ///     <para>
        ///     A rule that returns no name, or throws, gives a <see cref="DatabaseException"/> naming
        ///     the type, when it is first described on the database; a type configured with
        ///     <c>Entity&lt;T&gt;</c> is described when the host starts. The command builder of the
        ///     database must derive from <see cref="RelationalCommandBuilder"/>, as those of the
        ///     provider packages do: resolving it fails with a <see cref="DatabaseException"/> otherwise.
        ///     </para>
        /// </remarks>
        public static IDatabaseBuilder Conventions(this IDatabaseBuilder builder, Action<ConventionsBuilder> configure)
        {
            ArgumentNullException.ThrowIfNull(builder);
            ArgumentNullException.ThrowIfNull(configure);

            var registration = builder.Services
                .Where(d => d.ServiceType == typeof(ConventionsRegistration))
                .Select(d => (ConventionsRegistration)d.ImplementationInstance!)
                .FirstOrDefault(r => r.Name == builder.Name);
            if (registration is null)
            {
                registration = new ConventionsRegistration(builder.Name, new ModelConventions());
                builder.Services.AddSingleton(registration);
            }

            configure(new ConventionsBuilder(registration.Conventions));
            return builder;
        }

        /// <summary>
        ///     Stores the properties of one type in this database through <paramref name="handler"/>.
        /// </summary>
        /// <param name="builder">The builder of the database, as <c>AddSqlServerDatabase</c> and its siblings return it.</param>
        /// <param name="handler">
        ///     Any <see cref="TypeHandler.ClrType"/>, a type the library maps and an enum included:
        ///     every property of that type then goes through the handler. Any
        ///     <see cref="TypeHandler.StoredType"/>, a type only the provider knows included. Neither may
        ///     be a <see cref="Nullable{T}"/>: nullable properties are served by the handler of the type
        ///     they wrap.
        /// </param>
        /// <returns>The builder, to register the next one.</returns>
        /// <remarks>
        ///     The command builder of the database must derive from <see cref="RelationalCommandBuilder"/>,
        ///     as those of the provider packages do: resolving it fails with a
        ///     <see cref="DatabaseException"/> otherwise.
        /// </remarks>
        /// <exception cref="ArgumentException">One of the two types is a <see cref="Nullable{T}"/>.</exception>
        /// <exception cref="InvalidOperationException">This database already has a handler for the type.</exception>
        public static IDatabaseBuilder AddTypeHandler(this IDatabaseBuilder builder, TypeHandler handler)
        {
            ArgumentNullException.ThrowIfNull(builder);
            ArgumentNullException.ThrowIfNull(handler);

            var type = handler.ClrType;
            var storedType = handler.StoredType;

            if (Nullable.GetUnderlyingType(type) is not null || Nullable.GetUnderlyingType(storedType) is not null)
                throw new ArgumentException($"A type handler cannot be declared on a Nullable<>: '{type}' stored as '{storedType}'. Declare it on the type itself; nullable properties use it too.", nameof(handler));

            if (builder.Services.Any(d => d.ServiceType == typeof(TypeHandlerRegistration)
                    && d.ImplementationInstance is TypeHandlerRegistration registered
                    && registered.Name == builder.Name
                    && registered.Handler.ClrType == type))
            {
                var database = builder.Name is null ? "The default database" : $"The database '{builder.Name}'";
                throw new InvalidOperationException($"{database} already has a type handler for '{type}'.");
            }

            builder.Services.AddSingleton(new TypeHandlerRegistration(builder.Name, handler));
            return builder;
        }

        /// <summary>
        ///     <see cref="AddTypeHandler(IDatabaseBuilder, TypeHandler)"/> for a conversion written as
        ///     two functions.
        /// </summary>
        /// <param name="builder">The builder of the database.</param>
        /// <param name="toStored">The value to write for a property value. Returning null writes NULL.</param>
        /// <param name="fromStored">The property value for what the column holds.</param>
        /// <returns>The builder, to register the next one.</returns>
        public static IDatabaseBuilder AddTypeHandler<T, TStored>(this IDatabaseBuilder builder, Func<T, TStored> toStored, Func<TStored, T> fromStored)
        {
            ArgumentNullException.ThrowIfNull(toStored);
            ArgumentNullException.ThrowIfNull(fromStored);

            return builder.AddTypeHandler(new DelegateTypeHandler<T, TStored>(toStored, fromStored));
        }

        /// <summary>
        ///     Replaces or extends the type mapper of this database: how each column is declared and
        ///     which handler, if any, converts it.
        /// </summary>
        /// <param name="builder">The builder of the database, as <c>AddSqlServerDatabase</c> and its siblings return it.</param>
        /// <param name="mapper">
        ///     Given the mapper so far, returns the one to use. The first call is given the mapper of
        ///     the provider, with the handlers of <c>AddTypeHandler</c> whenever they were registered;
        ///     each further call is given what the one before returned. Ignore the argument to replace
        ///     everything; ask it first or last to extend it. Called once, when the command builder of
        ///     the database is created.
        /// </param>
        /// <returns>The builder, to configure the database further.</returns>
        /// <remarks>
        ///     The command builder of the database must derive from <see cref="RelationalCommandBuilder"/>,
        ///     as those of the provider packages do: resolving it fails with a
        ///     <see cref="DatabaseException"/> otherwise, as it does when <paramref name="mapper"/>
        ///     returns <c>null</c>.
        /// </remarks>
        public static IDatabaseBuilder UseTypeMapper(this IDatabaseBuilder builder, Func<TypeMapper, TypeMapper> mapper)
        {
            ArgumentNullException.ThrowIfNull(builder);
            ArgumentNullException.ThrowIfNull(mapper);

            builder.Services.AddSingleton(new TypeMapperRegistration(builder.Name, mapper));
            return builder;
        }

        private static string Describe(string? name) => name is null ? "the default database" : $"the database '{name}'";

        //A builder carries what was registered on its database, and the descriptors made with it are
        //cached on the instance: a second database would read and write with the tables of the first,
        //or replace them, without an error.
        private static ICommandBuilder Claimed(ICommandBuilder commandBuilder, DatabaseRegistration claimant)
        {
            if (commandBuilder is RelationalCommandBuilder relational && relational.Claim(claimant) is var holder && !ReferenceEquals(holder, claimant))
            {
                var other = holder.Name == claimant.Name ? $"{Describe(holder.Name)} of another service collection" : Describe(holder.Name);
                throw new InvalidOperationException($"The command builder factory of {Describe(claimant.Name)} returned the instance that {other} already uses. The factory must return a new builder for each database.");
            }

            return commandBuilder;
        }

        /// <summary>
        ///     Hands a new command builder the table mappings, handlers, type mappers, entity
        ///     configurations and conventions registered on its database, and the key generators the configurations
        ///     name, resolved from the service provider now. The descriptor of every configured entity
        ///     is built here, so that an invalid model fails when the database is created rather than
        ///     on its first query. The builder keeps no reference to the provider.
        /// </summary>
        private static ICommandBuilder WithMapping(ICommandBuilder commandBuilder, IServiceProvider provider, string? name, Dictionary<Type, TableName> tables, List<TypeHandler> handlers, List<Func<TypeMapper, TypeMapper>> mappers, List<EntityConfiguration> entities, ModelConventions? conventions)
        {
            if (tables.Count == 0 && handlers.Count == 0 && mappers.Count == 0 && entities.Count == 0 && conventions is null)
                return commandBuilder;

            var database = Describe(name);
            if (commandBuilder is not RelationalCommandBuilder relational)
            {
                var registered = handlers.Count > 0 ? "Type handlers are" : mappers.Count > 0 ? "A type mapper is" : tables.Count > 0 ? "A table mapping is" : entities.Count > 0 ? "An entity configuration is" : "Conventions are";
                throw new DatabaseException($"{registered} registered on {database}, but its command builder '{commandBuilder.GetType().Name}' does not derive from {nameof(RelationalCommandBuilder)}.");
            }

            var twice = entities.Find(e => e.Table is not null && tables.ContainsKey(e.Type));
            if (twice is not null)
                throw new InvalidOperationException($"Both MapTable and Entity<{twice.Type.Name}>().Table name the table of '{twice.Type.Name}' on {database}: keep one.");

            if (tables.Count > 0)
                relational.TableMappings = tables;

            if (handlers.Count > 0)
                relational.TypeHandlers = new TypeHandlerCollection(handlers);

            if (entities.Count > 0)
            {
                relational.EntityConfigurations = entities.ToDictionary(e => e.Type);
                relational.ConfiguredKeyGenerators = ResolveKeyGenerators(entities, provider);
            }

            relational.Conventions = conventions;

            //After the handlers: the mapper of the provider serves them.
            relational.UseTypeMappers(mappers, database);

            //Last: a descriptor is kept with everything it was built from.
            foreach (var entity in entities)
                TableDescriptorFactory.Create(entity.Type, relational);

            return relational;
        }

        /// <summary>
        ///     The generator of each type <c>Entity&lt;T&gt;().Key(...).Generated&lt;TGenerator&gt;()</c>
        ///     names on a database, resolved once, when it is created: the one registered in its service
        ///     provider, else one made with its services. Every entity and every operation of the
        ///     database then uses that instance, even after the provider is disposed.
        /// </summary>
        private static Dictionary<Type, IKeyGenerator> ResolveKeyGenerators(List<EntityConfiguration> entities, IServiceProvider provider)
        {
            var generators = new Dictionary<Type, IKeyGenerator>();
            foreach (var entity in entities)
            {
                foreach (var (property, column) in entity.Columns)
                {
                    //Given as an instance, ignored afterwards, or already resolved for another one.
                    if (column.KeyGenerator is not null || !column.Included || column.KeyGeneratorType is not { } type || generators.ContainsKey(type))
                        continue;

                    generators.Add(type, (IKeyGenerator?)provider.GetService(type) ?? Activate(type, provider, $"{entity.Type.Name}.{property}"));
                }
            }
            return generators;
        }

        //A generator named in code that the container does not hold: its constructor is given the
        //services of the database.
        private static IKeyGenerator Activate(Type type, IServiceProvider services, string name)
        {
            try
            {
                return (IKeyGenerator)ActivatorUtilities.CreateInstance(services, type);
            }
            catch (InvalidOperationException exception)
            {
                throw new DatabaseException($"{name}: the KeyGenerator '{type.Name}' is not registered in the service provider of the database, and cannot be made from its services: {exception.Message}", exception);
            }
        }

        /// <summary>Marks a name as taken, so that registering it twice fails with a clear message.</summary>
        internal sealed record DatabaseRegistration(string? Name);

        private sealed record TableMapRegistration(string? Name, Type Type, TableName Table);

        [Obsolete("Static configuration is replaced by dependency injection: register the provider with services.AddSqlServerDatabase(...), AddMySqlDatabase(...) or AddPostgreSqlDatabase(...), and the database and the connections it opens carry their own logger and options. This member is kept until the next major version.")]
        public static void UseDatabase(this ServiceProvider app)
        {
            ConnectionExtensions.Logger = ResolveLogger(app);

            var options = app.GetService<IOptions<DatabaseOptions>>();
            if (options is not null)
                ConnectionExtensions.DatabaseOptions = options.Value;
        }

        [Obsolete("Static configuration is replaced by dependency injection: register the provider with services.AddSqlServerDatabase(...), AddMySqlDatabase(...) or AddPostgreSqlDatabase(...), and the database and the connections it opens carry their own logger and options. This member is kept until the next major version.")]
        public static void UseDatabase(this IHost app)
        {
            ConnectionExtensions.Logger = ResolveLogger(app.Services);

            var options = app.Services.GetService<IOptions<DatabaseOptions>>();
            if (options is not null)
                ConnectionExtensions.DatabaseOptions = options.Value;
        }

        /// <summary>
        ///     A standard host registers <see cref="ILoggerFactory"/> and <c>ILogger&lt;T&gt;</c>, never a
        ///     bare <see cref="ILogger"/>: the factory comes first, a registered bare logger is the
        ///     fallback, and without either the library does not log.
        /// </summary>
        private static ILogger? ResolveLogger(IServiceProvider services)
        {
            var factory = services.GetService<ILoggerFactory>();
            return factory is not null
                ? factory.CreateLogger("cl2j.Database")
                : services.GetService<ILogger>();
        }
    }
}
