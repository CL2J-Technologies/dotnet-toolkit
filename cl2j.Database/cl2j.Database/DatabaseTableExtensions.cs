using System.Data.Common;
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
        ///     The default table of <typeparamref name="T"/>: the one <c>MapTable</c> gave it on the
        ///     database of the connection, else the one its <c>[Table]</c> names, else the one named
        ///     after the type.
        /// </summary>
        /// <param name="connection">The connection the operations run on. It is opened when needed and never closed.</param>
        /// <param name="transaction">The transaction every operation of the view runs in.</param>
        public static DatabaseTable<T> Table<T>(this DbConnection connection, DbTransaction? transaction = null)
        {
            ArgumentNullException.ThrowIfNull(connection);

            return new DatabaseTable<T>(connection, null, transaction);
        }

        /// <summary>Another table holding <typeparamref name="T"/>.</summary>
        /// <param name="connection">The connection the operations run on. It is opened when needed and never closed.</param>
        /// <param name="name">The name of the table, as one identifier: a dot is part of it. It is quoted, whatever it holds.</param>
        /// <param name="schema">Its schema; <c>null</c> for the default one of the server. Nothing is inherited from <c>[Table]</c> or <c>MapTable</c>.</param>
        /// <param name="transaction">The transaction every operation of the view runs in.</param>
        /// <exception cref="ArgumentException">The name is blank, or a schema is given and is blank.</exception>
        public static DatabaseTable<T> Table<T>(this DbConnection connection, string name, string? schema = null, DbTransaction? transaction = null)
        {
            ArgumentNullException.ThrowIfNull(connection);

            return new DatabaseTable<T>(connection, TableName.Create(name, schema), transaction);
        }

        /// <summary>
        ///     The default table of <typeparamref name="T"/> on this database, with a connection opened
        ///     for each operation.
        /// </summary>
        public static DatabaseTable<T> Table<T>(this IDatabase database)
        {
            ArgumentNullException.ThrowIfNull(database);

            return new DatabaseTable<T>(database, null);
        }

        /// <summary>Another table holding <typeparamref name="T"/> on this database, with a connection opened for each operation.</summary>
        /// <param name="database">The database.</param>
        /// <param name="name">The name of the table, as one identifier: a dot is part of it. It is quoted, whatever it holds.</param>
        /// <param name="schema">Its schema; <c>null</c> for the default one of the server. Nothing is inherited from <c>[Table]</c> or <c>MapTable</c>.</param>
        /// <exception cref="ArgumentException">The name is blank, or a schema is given and is blank.</exception>
        public static DatabaseTable<T> Table<T>(this IDatabase database, string name, string? schema = null)
        {
            ArgumentNullException.ThrowIfNull(database);

            return new DatabaseTable<T>(database, TableName.Create(name, schema));
        }
    }
}
