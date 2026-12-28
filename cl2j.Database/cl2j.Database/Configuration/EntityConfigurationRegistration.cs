namespace cl2j.Database.Configuration
{
    /// <summary>
    ///     The configuration of one type on one database, as <c>Entity&lt;T&gt;</c> registers it in the
    ///     service collection: once per type and database, the further calls recording into it.
    /// </summary>
    /// <param name="Name">The name of the database; <c>null</c> for the default one.</param>
    /// <param name="Configuration">What the calls recorded.</param>
    internal sealed record EntityConfigurationRegistration(string? Name, EntityConfiguration Configuration);
}
