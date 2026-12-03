namespace cl2j.Database.Descriptors
{
    /// <summary>
    ///     The table a view or a mapping gives a type: one identifier, and the schema it is in when
    ///     that is not the default one of the server.
    /// </summary>
    internal sealed record TableName(string Name, string? Schema)
    {
        /// <exception cref="ArgumentException">The name is blank, or a schema is given and is blank.</exception>
        public static TableName Create(string name, string? schema)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            if (schema is not null)
                ArgumentException.ThrowIfNullOrWhiteSpace(schema);

            return new TableName(name, schema);
        }
    }
}
