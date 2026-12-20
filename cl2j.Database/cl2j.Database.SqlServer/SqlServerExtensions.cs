using System.Runtime.CompilerServices;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Databases;
using Microsoft.Extensions.DependencyInjection;

namespace cl2j.Database.SqlServer
{
    /// <summary>
    ///     Dependency injection registration of the SQL Server provider.
    /// </summary>
    public static class SqlServerDatabaseExtensions
    {
        /// <summary>
        ///     Registers the SQL Server database: its <see cref="ICommandBuilder"/>, its
        ///     <see cref="DatabaseOptions"/> and the <see cref="IDatabase"/> that receives them, so
        ///     that <see cref="IDatabase"/> can be injected anywhere. The options are validated when
        ///     the host starts: a missing <see cref="DatabaseOptions.ConnectionString"/> stops the
        ///     application there, not at the first query.
        /// </summary>
        /// <param name="services">The service collection.</param>
        /// <param name="configure">Sets the options. <see cref="DatabaseOptions.ConnectionString"/> is required.</param>
        /// <returns>A builder to continue configuring this database.</returns>
        //The priority keeps a bare null for the options, which both forms could take, meaning this one.
        [OverloadResolutionPriority(1)]
        public static IDatabaseBuilder AddSqlServerDatabase(this IServiceCollection services, Action<DatabaseOptions> configure)
            => services.AddDatabaseProvider(null, configure, () => new SqlServerCommandBuilder(), CreateDatabase);

        /// <summary>
        ///     Registers a named SQL Server database, next to any other: a different server, or
        ///     the same one with different options or logger level. Resolve it with
        ///     <c>[FromKeyedServices(name)] IDatabase</c> or
        ///     <c>GetRequiredKeyedService&lt;IDatabase&gt;(name)</c>; its options are
        ///     <c>IOptionsMonitor&lt;DatabaseOptions&gt;.Get(name)</c>.
        /// </summary>
        /// <param name="services">The service collection.</param>
        /// <param name="name">The name of this database. Must be unique among the databases in the container.</param>
        /// <param name="configure">Sets the options. <see cref="DatabaseOptions.ConnectionString"/> is required.</param>
        /// <returns>A builder to continue configuring this database.</returns>
        //The priority keeps a bare null for the options, which both forms could take, meaning this one.
        [OverloadResolutionPriority(1)]
        public static IDatabaseBuilder AddSqlServerDatabase(this IServiceCollection services, string name, Action<DatabaseOptions> configure)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            return services.AddDatabaseProvider(name, configure, () => new SqlServerCommandBuilder(), CreateDatabase);
        }

        /// <summary>
        ///     <see cref="AddSqlServerDatabase(IServiceCollection, Action{DatabaseOptions})"/> with options set
        ///     with the <see cref="IServiceProvider"/>, for a value that is read when the database is first
        ///     needed and not when it is registered: a connection string of the configuration of the
        ///     application, for instance. <paramref name="configure"/> is called once, when the options are
        ///     first needed: when the host validates them at start, else when the database is first resolved.
        /// </summary>
        /// <param name="services">The service collection.</param>
        /// <param name="configure">Sets the options, with the service provider of the application. <see cref="DatabaseOptions.ConnectionString"/> is required.</param>
        /// <returns>A builder to continue configuring this database.</returns>
        public static IDatabaseBuilder AddSqlServerDatabase(this IServiceCollection services, Action<IServiceProvider, DatabaseOptions> configure)
            => services.AddDatabaseProvider(null, configure, _ => new SqlServerCommandBuilder(), CreateDatabase);

        /// <summary>
        ///     <see cref="AddSqlServerDatabase(IServiceCollection, string, Action{DatabaseOptions})"/> with options
        ///     set with the <see cref="IServiceProvider"/>: see
        ///     <see cref="AddSqlServerDatabase(IServiceCollection, Action{IServiceProvider, DatabaseOptions})"/>.
        /// </summary>
        /// <param name="services">The service collection.</param>
        /// <param name="name">The name of this database. Must be unique among the databases in the container.</param>
        /// <param name="configure">Sets the options, with the service provider of the application. <see cref="DatabaseOptions.ConnectionString"/> is required.</param>
        /// <returns>A builder to continue configuring this database.</returns>
        public static IDatabaseBuilder AddSqlServerDatabase(this IServiceCollection services, string name, Action<IServiceProvider, DatabaseOptions> configure)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            return services.AddDatabaseProvider(name, configure, _ => new SqlServerCommandBuilder(), CreateDatabase);
        }

        /// <summary>
        ///     Registers the SQL Server database with a command builder of your own, derived from
        ///     <see cref="SqlServerCommandBuilder"/>, in place of the one of the library.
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
        //The priority keeps a bare null for the options, which both forms could take, meaning this one.
        [OverloadResolutionPriority(1)]
        public static IDatabaseBuilder AddSqlServerDatabase<TBuilder>(this IServiceCollection services, Action<DatabaseOptions> configure, Func<IServiceProvider, TBuilder> builder)
            where TBuilder : SqlServerCommandBuilder
        {
            ArgumentNullException.ThrowIfNull(builder);
            return services.AddDatabaseProvider(null, configure, builder, CreateDatabase);
        }

        /// <summary>
        ///     Registers a named SQL Server database with a command builder of your own, derived from
        ///     <see cref="SqlServerCommandBuilder"/>. Each named database can have its own kind.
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
        //The priority keeps a bare null for the options, which both forms could take, meaning this one.
        [OverloadResolutionPriority(1)]
        public static IDatabaseBuilder AddSqlServerDatabase<TBuilder>(this IServiceCollection services, string name, Action<DatabaseOptions> configure, Func<IServiceProvider, TBuilder> builder)
            where TBuilder : SqlServerCommandBuilder
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            ArgumentNullException.ThrowIfNull(builder);
            return services.AddDatabaseProvider(name, configure, builder, CreateDatabase);
        }

        /// <summary>
        ///     <see cref="AddSqlServerDatabase{TBuilder}(IServiceCollection, Action{DatabaseOptions}, Func{IServiceProvider, TBuilder})"/>
        ///     with options set with the <see cref="IServiceProvider"/>: a value that is read when the database is
        ///     first needed and not when it is registered, a connection string of the configuration of the
        ///     application, for instance. <paramref name="configure"/> is called once, when the options are
        ///     first needed: when the host validates them at start, else when the database is first resolved.
        /// </summary>
        /// <typeparam name="TBuilder">The derived command builder.</typeparam>
        /// <param name="services">The service collection.</param>
        /// <param name="configure">Sets the options, with the service provider of the application. <see cref="DatabaseOptions.ConnectionString"/> is required.</param>
        /// <param name="builder">
        ///     Makes the command builder, once, from the service provider. It must return a new
        ///     instance: a builder carries the table mappings, handlers, type mappers and entity
        ///     configurations of one database, and the builder another database uses is refused.
        /// </param>
        /// <returns>A builder to continue configuring this database.</returns>
        public static IDatabaseBuilder AddSqlServerDatabase<TBuilder>(this IServiceCollection services, Action<IServiceProvider, DatabaseOptions> configure, Func<IServiceProvider, TBuilder> builder)
            where TBuilder : SqlServerCommandBuilder
        {
            ArgumentNullException.ThrowIfNull(builder);
            return services.AddDatabaseProvider(null, configure, builder, CreateDatabase);
        }

        /// <summary>
        ///     <see cref="AddSqlServerDatabase{TBuilder}(IServiceCollection, string, Action{DatabaseOptions}, Func{IServiceProvider, TBuilder})"/>
        ///     with options set with the <see cref="IServiceProvider"/>: see
        ///     <see cref="AddSqlServerDatabase{TBuilder}(IServiceCollection, Action{IServiceProvider, DatabaseOptions}, Func{IServiceProvider, TBuilder})"/>.
        /// </summary>
        /// <typeparam name="TBuilder">The derived command builder.</typeparam>
        /// <param name="services">The service collection.</param>
        /// <param name="name">The name of this database. Must be unique among the databases in the container.</param>
        /// <param name="configure">Sets the options, with the service provider of the application. <see cref="DatabaseOptions.ConnectionString"/> is required.</param>
        /// <param name="builder">
        ///     Makes the command builder, once, from the service provider. It must return a new
        ///     instance: a builder carries the table mappings, handlers, type mappers and entity
        ///     configurations of one database, and the builder another database uses is refused.
        /// </param>
        /// <returns>A builder to continue configuring this database.</returns>
        public static IDatabaseBuilder AddSqlServerDatabase<TBuilder>(this IServiceCollection services, string name, Action<IServiceProvider, DatabaseOptions> configure, Func<IServiceProvider, TBuilder> builder)
            where TBuilder : SqlServerCommandBuilder
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            ArgumentNullException.ThrowIfNull(builder);
            return services.AddDatabaseProvider(name, configure, builder, CreateDatabase);
        }

        private static SqlServerDatabase CreateDatabase(DatabaseOptions options, ICommandBuilder commandBuilder, Microsoft.Extensions.Logging.ILogger logger)
            => new(options.ConnectionString!, options, logger, commandBuilder);
    }
}
