namespace cl2j.Database.Tests
{
    /// <summary>
    ///     Registers a provider in the process-wide registry, for the tests that need a command
    ///     builder but have no database. The one place the obsolete static entry point is called
    ///     from, rather than a pragma in every test class.
    /// </summary>
    internal static class TestProviders
    {
        public static void RegisterSqlServer()
        {
#pragma warning disable CS0618 // The tests of the static path need the static registry.
            cl2j.Database.SqlServer.SqlServer.Register();
#pragma warning restore CS0618
        }
    }
}
