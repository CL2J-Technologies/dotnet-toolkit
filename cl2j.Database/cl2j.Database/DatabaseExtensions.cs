using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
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
                services.AddSingleton(_ => commandBuilderFactory());
                services.AddSingleton<IDatabase>(CreateDatabase);
            }
            else
            {
                services.AddKeyedSingleton<ICommandBuilder>(name, (_, _) => commandBuilderFactory());
                services.AddKeyedSingleton<IDatabase>(name, (provider, _) => CreateDatabase(provider));
            }

            return new DatabaseBuilder(services, name);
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
