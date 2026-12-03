using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
using cl2j.Database.Exceptions;
using cl2j.Database.Helpers;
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
        /// <param name="commandBuilderFactory">Creates the provider's command builder, once.</param>
        /// <param name="databaseFactory">Creates the provider's database from its options, command builder and logger.</param>
        /// <returns>A builder to continue configuring this database.</returns>
        /// <exception cref="InvalidOperationException">A database with the same name is already registered.</exception>
        public static IDatabaseBuilder AddDatabaseProvider(
            this IServiceCollection services,
            string? name,
            Action<DatabaseOptions> configure,
            Func<ICommandBuilder> commandBuilderFactory,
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

            services.AddSingleton(new DatabaseRegistration(name));
            services.AddLogging();

            var optionsName = name ?? Options.DefaultName;
            services.AddOptions<DatabaseOptions>(optionsName).Configure(configure).ValidateOnStart();
            services.AddSingleton<IValidateOptions<DatabaseOptions>>(new DatabaseOptionsValidator(optionsName));

            ICommandBuilder CreateCommandBuilder(IServiceProvider provider) => WithTypeMapping(
                commandBuilderFactory(),
                name,
                [.. provider.GetServices<TypeHandlerRegistration>().Where(r => r.Name == name).Select(r => r.Handler)],
                [.. provider.GetServices<TypeMapperRegistration>().Where(r => r.Name == name).Select(r => r.Mapper)]);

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

        /// <summary>Hands a new command builder the handlers and type mappers registered on its database.</summary>
        private static ICommandBuilder WithTypeMapping(ICommandBuilder commandBuilder, string? name, List<TypeHandler> handlers, List<Func<TypeMapper, TypeMapper>> mappers)
        {
            if (handlers.Count == 0 && mappers.Count == 0)
                return commandBuilder;

            var database = name is null ? "the default database" : $"the database '{name}'";
            if (commandBuilder is not RelationalCommandBuilder relational)
            {
                var registered = handlers.Count > 0 ? "Type handlers are" : "A type mapper is";
                throw new DatabaseException($"{registered} registered on {database}, but its command builder '{commandBuilder.GetType().Name}' does not derive from {nameof(RelationalCommandBuilder)}.");
            }

            if (handlers.Count > 0)
                relational.TypeHandlers = new TypeHandlerCollection(handlers);

            //After the handlers: the mapper of the provider serves them.
            relational.UseTypeMappers(mappers, database);
            return relational;
        }

        /// <summary>Marks a name as taken, so that registering it twice fails with a clear message.</summary>
        private sealed record DatabaseRegistration(string? Name);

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
