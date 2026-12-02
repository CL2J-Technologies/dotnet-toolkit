namespace cl2j.Database.TypeHandlers
{
    /// <summary>
    ///     A handler waiting in the container for the database it was registered on:
    ///     <paramref name="Name"/> is that database's name, <c>null</c> for the default one.
    /// </summary>
    internal sealed record TypeHandlerRegistration(string? Name, TypeHandler Handler);
}
