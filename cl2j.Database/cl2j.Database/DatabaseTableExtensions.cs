using cl2j.Database.Databases;
using cl2j.Database.Descriptors;

namespace cl2j.Database
{
    /// <summary>
    ///     Gives a <see cref="DatabaseTable{T}"/>: the operations of the library on a table of the
    ///     caller's choosing.
    /// </summary>
    public static class DatabaseTableExtensions
    {
        /// <summary>
        ///     The default table of <typeparamref name="T"/> on this database, the one <c>MapTable</c>
        ///     gave it, else the one its <c>[Table]</c> names, else the one named after the type, with
        ///     a connection opened for each operation.
        /// </summary>
        /// <exception cref="NotSupportedException">The database does not derive from <see cref="BaseDatabase"/>.</exception>
        public static DatabaseTable<T> Table<T>(this IDatabase database)
        {
            ArgumentNullException.ThrowIfNull(database);

            return new DatabaseTable<T>(Configured(database), null);
        }

        /// <summary>Another table holding <typeparamref name="T"/> on this database, with a connection opened for each operation.</summary>
        /// <param name="database">The database.</param>
        /// <param name="name">The name of the table, as one identifier: a dot is part of it. It is quoted, whatever it holds.</param>
        /// <param name="schema">Its schema; <c>null</c> for the default one of the server. Nothing is inherited from <c>[Table]</c> or <c>MapTable</c>.</param>
        /// <exception cref="ArgumentException">The name is blank, or a schema is given and is blank.</exception>
        /// <exception cref="NotSupportedException">The database does not derive from <see cref="BaseDatabase"/>.</exception>
        public static DatabaseTable<T> Table<T>(this IDatabase database, string name, string? schema = null)
        {
            ArgumentNullException.ThrowIfNull(database);

            return new DatabaseTable<T>(Configured(database), TableName.Create(name, schema));
        }

        //A view runs with the connections and the configuration of its database, which no member of
        //IDatabase gives.
        private static BaseDatabase Configured(IDatabase database)
            => database as BaseDatabase
                ?? throw new NotSupportedException($"'{database.GetType().Name}' has no table views: derive from {nameof(BaseDatabase)}.");
    }
}
