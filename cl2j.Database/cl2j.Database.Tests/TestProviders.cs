namespace cl2j.Database.Tests
{
    /// <summary>
    ///     The command builders of the tests that have no database.
    /// </summary>
    internal static class TestProviders
    {
        /// <summary>A SQL Server command builder, for the tests that have no database.</summary>
        public static cl2j.Database.CommandBuilders.ICommandBuilder SqlServerBuilder() => new cl2j.Database.SqlServer.SqlServerCommandBuilder();
    }
}
