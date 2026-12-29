using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace cl2j.Database.SqlServer.Maintenance
{
    /// <summary>
    ///     Dependency injection registration of the SQL Server maintenance.
    /// </summary>
    public static class SqlServerMaintenanceExtensions
    {
        /// <summary>
        ///     Registers the maintenance of a database as <see cref="ISqlServerMaintenance"/>. The
        ///     options are validated when the host starts: a missing connection string or values that
        ///     contradict each other stop the application there.
        /// </summary>
        /// <param name="services">The service collection.</param>
        /// <param name="configure">Sets the options. <see cref="SqlServerMaintenanceOptions.ConnectionString"/> is required.</param>
        /// <returns>The service collection.</returns>
        /// <exception cref="InvalidOperationException">The maintenance is already registered.</exception>
        //The priority keeps a bare null for the options, which both forms could take, meaning this one.
        [OverloadResolutionPriority(1)]
        public static IServiceCollection AddSqlServerMaintenance(this IServiceCollection services, Action<SqlServerMaintenanceOptions> configure)
        {
            ArgumentNullException.ThrowIfNull(configure);
            return services.Add(null, (_, options) => configure(options));
        }

        /// <summary>
        ///     Registers a named maintenance, for one more database. Resolve it with
        ///     <c>[FromKeyedServices(name)] ISqlServerMaintenance</c> or
        ///     <c>GetRequiredKeyedService&lt;ISqlServerMaintenance&gt;(name)</c>.
        /// </summary>
        /// <param name="services">The service collection.</param>
        /// <param name="name">The name of this maintenance. Must be unique among the maintenances in the container.</param>
        /// <param name="configure">Sets the options. <see cref="SqlServerMaintenanceOptions.ConnectionString"/> is required.</param>
        /// <returns>The service collection.</returns>
        /// <exception cref="InvalidOperationException">A maintenance with this name is already registered.</exception>
        //The priority keeps a bare null for the options, which both forms could take, meaning this one.
        [OverloadResolutionPriority(1)]
        public static IServiceCollection AddSqlServerMaintenance(this IServiceCollection services, string name, Action<SqlServerMaintenanceOptions> configure)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            ArgumentNullException.ThrowIfNull(configure);
            return services.Add(name, (_, options) => configure(options));
        }

        /// <summary>
        ///     <see cref="AddSqlServerMaintenance(IServiceCollection, Action{SqlServerMaintenanceOptions})"/>
        ///     with options set with the <see cref="IServiceProvider"/>: a connection string of the
        ///     configuration of the application, for instance.
        /// </summary>
        /// <param name="services">The service collection.</param>
        /// <param name="configure">Sets the options, with the service provider of the application.</param>
        /// <returns>The service collection.</returns>
        /// <exception cref="InvalidOperationException">The maintenance is already registered.</exception>
        public static IServiceCollection AddSqlServerMaintenance(this IServiceCollection services, Action<IServiceProvider, SqlServerMaintenanceOptions> configure)
        {
            ArgumentNullException.ThrowIfNull(configure);
            return services.Add(null, configure);
        }

        /// <summary>
        ///     <see cref="AddSqlServerMaintenance(IServiceCollection, string, Action{SqlServerMaintenanceOptions})"/>
        ///     with options set with the <see cref="IServiceProvider"/>.
        /// </summary>
        /// <param name="services">The service collection.</param>
        /// <param name="name">The name of this maintenance. Must be unique among the maintenances in the container.</param>
        /// <param name="configure">Sets the options, with the service provider of the application.</param>
        /// <returns>The service collection.</returns>
        /// <exception cref="InvalidOperationException">A maintenance with this name is already registered.</exception>
        public static IServiceCollection AddSqlServerMaintenance(this IServiceCollection services, string name, Action<IServiceProvider, SqlServerMaintenanceOptions> configure)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            ArgumentNullException.ThrowIfNull(configure);
            return services.Add(name, configure);
        }

        private static SqlServerMaintenance Create(IServiceProvider provider, string optionsName)
        {
            var options = provider.GetRequiredService<IOptionsMonitor<SqlServerMaintenanceOptions>>().Get(optionsName);
            var logger = provider.GetService<ILoggerFactory>()?.CreateLogger<SqlServerMaintenance>() ?? (ILogger)NullLogger.Instance;

            //Longer than the budget, whose end cancels first: the 30 seconds of SqlClient would stop a rebuild.
            var store = new MaintenanceStore(options.ConnectionString, options.TimeBudget + TimeSpan.FromMinutes(1), logger);
            return new SqlServerMaintenance(options, store, provider.GetService<TimeProvider>() ?? TimeProvider.System, logger);
        }

        private static IServiceCollection Add(this IServiceCollection services, string? name, Action<IServiceProvider, SqlServerMaintenanceOptions> configure)
        {
            ArgumentNullException.ThrowIfNull(services);

            if (services.Any(d => d.ServiceType == typeof(ISqlServerMaintenance) && Equals(d.ServiceKey, name)))
                throw new InvalidOperationException(name is null
                    ? "The SQL Server maintenance is already registered."
                    : $"The SQL Server maintenance '{name}' is already registered.");

            var optionsName = name ?? Options.DefaultName;
            services.AddOptions<SqlServerMaintenanceOptions>(optionsName)
                .Configure<IServiceProvider>((options, provider) => configure(provider, options))
                .ValidateOnStart()
                    .Services.AddSingleton<IValidateOptions<SqlServerMaintenanceOptions>>(new SqlServerMaintenanceOptionsValidator(optionsName));

            if (name is null)
                services.AddSingleton<ISqlServerMaintenance>(provider => Create(provider, optionsName));
            else
                services.AddKeyedSingleton<ISqlServerMaintenance>(name, (provider, _) => Create(provider, optionsName));

            return services;
        }
    }
}
