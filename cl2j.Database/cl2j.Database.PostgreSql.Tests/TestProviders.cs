namespace cl2j.Database.PostgreSql.Tests
{
    /// <summary>
    ///     Registers the provider in the process-wide registry, for the tests that need a command
    ///     builder but have no database. The one place the obsolete static entry point is called
    ///     from, rather than a pragma in every test class.
    /// </summary>
    internal static class TestProviders
    {
        public static void RegisterPostgreSql()
        {
#pragma warning disable CS0618 // The tests of the static path need the static registry.
            cl2j.Database.PostgreSql.PostgreSql.Register();
#pragma warning restore CS0618
        }
    }
}
