using System.Collections.Concurrent;
using System.ComponentModel;
using System.Data.Common;
using System.Runtime.CompilerServices;

namespace cl2j.Database.Helpers
{
    /// <summary>
    ///     Where the readers written by the source generator register themselves. The generated code
    ///     calls <see cref="Register{T}"/> from a module initializer of the assembly that declares the
    ///     entity; nothing else should.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class GeneratedDbReaders
    {
        private static readonly ConcurrentDictionary<Type, object> Registrations = [];

        /// <summary>Registers the generated reader of <typeparamref name="T"/>.</summary>
        /// <param name="shape">The mapping the generator saw, compared with the one seen at run time before the reader is used.</param>
        /// <param name="columnNames">The column names, in the order of the ordinals <paramref name="read"/> expects.</param>
        /// <param name="read">
        ///     Reads the current row. Its third argument holds the type handlers of the database being
        ///     read, in the order of the ordinals, or is null when no column has one.
        /// </param>
        public static void Register<T>(string shape, string[] columnNames, Func<DbDataReader, int[], object?[]?, T> read)
        {
            ArgumentNullException.ThrowIfNull(shape);
            ArgumentNullException.ThrowIfNull(columnNames);
            ArgumentNullException.ThrowIfNull(read);

            Registrations[typeof(T)] = new Registration<T>(shape, columnNames, read);
        }

        internal static Registration<T>? Find<T>()
        {
            var type = typeof(T);
            if (Registrations.TryGetValue(type, out var found))
                return (Registration<T>)found;

            //A module initializer runs before the first method of its assembly executes, which a read
            //does not guarantee: an entity declared in one assembly can be read from another before
            //anything in its own has run. Running the module constructor is what the runtime would do
            //next anyway (the entity's own setters would trigger it). It is idempotent, and it waits
            //for an initializer another thread is running, so a concurrent first read cannot miss the
            //registration. The caller caches the outcome, so this runs once per type.
            RuntimeHelpers.RunModuleConstructor(type.Module.ModuleHandle);
            return Registrations.TryGetValue(type, out found) ? (Registration<T>)found : null;
        }

        internal sealed record Registration<T>(string Shape, string[] ColumnNames, Func<DbDataReader, int[], object?[]?, T> Read);
    }
}
