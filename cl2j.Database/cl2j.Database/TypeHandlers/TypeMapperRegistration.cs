namespace cl2j.Database.TypeHandlers
{
    /// <summary>
    ///     A <c>UseTypeMapper</c> waiting in the container for the database it was called on:
    ///     <paramref name="Name"/> is that database's name, <c>null</c> for the default one.
    /// </summary>
    internal sealed record TypeMapperRegistration(string? Name, Func<TypeMapper, TypeMapper> Mapper);
}
