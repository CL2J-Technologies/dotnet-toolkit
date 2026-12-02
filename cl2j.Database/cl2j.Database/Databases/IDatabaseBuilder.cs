using Microsoft.Extensions.DependencyInjection;

namespace cl2j.Database.Databases
{
    /// <summary>
    ///     Returned by the provider registrations (<c>AddSqlServerDatabase</c> and its siblings),
    ///     so that further per-database configuration can be added by extension methods on it
    ///     without the registration methods growing a parameter each time.
    /// </summary>
    public interface IDatabaseBuilder
    {
        /// <summary>The service collection the database was registered in.</summary>
        IServiceCollection Services { get; }

        /// <summary>
        ///     The name of the configuration, or <c>null</c> for the default one. A named database
        ///     is resolved with <c>GetRequiredKeyedService&lt;IDatabase&gt;(name)</c> or
        ///     <c>[FromKeyedServices(name)]</c>, and its options with
        ///     <c>IOptionsMonitor&lt;DatabaseOptions&gt;.Get(name)</c>.
        /// </summary>
        string? Name { get; }
    }

    internal sealed class DatabaseBuilder(IServiceCollection services, string? name) : IDatabaseBuilder
    {
        public IServiceCollection Services { get; } = services;

        public string? Name { get; } = name;
    }
}
