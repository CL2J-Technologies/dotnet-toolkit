using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
using Microsoft.Extensions.DependencyInjection;

namespace cl2j.Database.MySql
{
    /// <summary>
    ///     Dependency injection registration of the MySQL provider.
    /// </summary>
    public static class MySqlDatabaseExtensions
    {
        /// <summary>
        ///     Registers the MySQL database: its <see cref="ICommandBuilder"/>, its
        ///     <see cref="DatabaseOptions"/> and the <see cref="IDatabase"/> that receives them, so
        ///     that <see cref="IDatabase"/> can be injected anywhere. The options are validated when
        ///     the host starts: a missing <see cref="DatabaseOptions.ConnectionString"/> stops the
        ///     application there, not at the first query.
        /// </summary>
        /// <param name="services">The service collection.</param>
        /// <param name="configure">Sets the options. <see cref="DatabaseOptions.ConnectionString"/> is required.</param>
        /// <returns>A builder to continue configuring this database.</returns>
        public static IDatabaseBuilder AddMySqlDatabase(this IServiceCollection services, Action<DatabaseOptions> configure)
            => services.AddDatabaseProvider(null, configure, () => new MySqlCommandBuilder(), CreateDatabase);

        /// <summary>
        ///     Registers a named MySQL database, next to any other: a different server, or
        ///     the same one with different options or logger level. Resolve it with
        ///     <c>[FromKeyedServices(name)] IDatabase</c> or
        ///     <c>GetRequiredKeyedService&lt;IDatabase&gt;(name)</c>; its options are
        ///     <c>IOptionsMonitor&lt;DatabaseOptions&gt;.Get(name)</c>.
        /// </summary>
        /// <param name="services">The service collection.</param>
        /// <param name="name">The name of this database. Must be unique among the databases in the container.</param>
        /// <param name="configure">Sets the options. <see cref="DatabaseOptions.ConnectionString"/> is required.</param>
        /// <returns>A builder to continue configuring this database.</returns>
        public static IDatabaseBuilder AddMySqlDatabase(this IServiceCollection services, string name, Action<DatabaseOptions> configure)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            return services.AddDatabaseProvider(name, configure, () => new MySqlCommandBuilder(), CreateDatabase);
        }

        /// <summary>
        ///     Registers the MySQL database with a command builder of your own, derived from
        ///     <see cref="MySqlCommandBuilder"/>, in place of the one of the library.
        /// </summary>
        /// <typeparam name="TBuilder">The derived command builder.</typeparam>
        /// <param name="services">The service collection.</param>
        /// <param name="configure">Sets the options. <see cref="DatabaseOptions.ConnectionString"/> is required.</param>
        /// <param name="builder">
        ///     Makes the command builder, once, from the service provider. It must return a new
        ///     instance: a builder carries the table mappings, handlers, type mappers and entity
        ///     configurations of one database, and the builder another database uses is refused.
        /// </param>
        /// <returns>A builder to continue configuring this database.</returns>
        public static IDatabaseBuilder AddMySqlDatabase<TBuilder>(this IServiceCollection services, Action<DatabaseOptions> configure, Func<IServiceProvider, TBuilder> builder)
            where TBuilder : MySqlCommandBuilder
        {
            ArgumentNullException.ThrowIfNull(builder);
            return services.AddDatabaseProvider(null, configure, builder, CreateDatabase);
        }

        /// <summary>
        ///     Registers a named MySQL database with a command builder of your own, derived from
        ///     <see cref="MySqlCommandBuilder"/>. Each named database can have its own kind.
        /// </summary>
        /// <typeparam name="TBuilder">The derived command builder.</typeparam>
        /// <param name="services">The service collection.</param>
        /// <param name="name">The name of this database. Must be unique among the databases in the container.</param>
        /// <param name="configure">Sets the options. <see cref="DatabaseOptions.ConnectionString"/> is required.</param>
        /// <param name="builder">
        ///     Makes the command builder, once, from the service provider. It must return a new
        ///     instance: a builder carries the table mappings, handlers, type mappers and entity
        ///     configurations of one database, and the builder another database uses is refused.
        /// </param>
        /// <returns>A builder to continue configuring this database.</returns>
        public static IDatabaseBuilder AddMySqlDatabase<TBuilder>(this IServiceCollection services, string name, Action<DatabaseOptions> configure, Func<IServiceProvider, TBuilder> builder)
            where TBuilder : MySqlCommandBuilder
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            ArgumentNullException.ThrowIfNull(builder);
            return services.AddDatabaseProvider(name, configure, builder, CreateDatabase);
        }

        private static MySqlDatabase CreateDatabase(DatabaseOptions options, ICommandBuilder commandBuilder, Microsoft.Extensions.Logging.ILogger logger)
            => new(options.ConnectionString!, options, logger, commandBuilder);
    }
}
