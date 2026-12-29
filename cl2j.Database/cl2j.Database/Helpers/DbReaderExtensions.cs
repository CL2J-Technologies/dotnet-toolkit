using System.Buffers;
using System.Collections.Concurrent;
using System.Data.Common;
using System.Runtime.CompilerServices;
using cl2j.Database.Descriptors;
using cl2j.Database.Exceptions;

namespace cl2j.Database.Helpers
{
    public static class DbReaderExtensions
    {
        /// <summary>
        ///     The <see cref="AppContext"/> switch that makes every read use the reader built at run
        ///     time, even for a type the source generator wrote one for. A safety valve: the two readers
        ///     behave the same, and the generated one is faster to start.
        /// </summary>
        public const string DisableGeneratedReadersSwitch = "cl2j.Database.DisableGeneratedReaders";

        //Keyed by type only: a reader depends on the type's mapping, never on the provider, which is
        //why every conversion in DbReaderValues reads all three providers' shapes.
        private static readonly ConcurrentDictionary<Type, object> RowReaders = [];

        //Handlers, Entity<T> and conventions are what a database adds to the mapping: a reader built from one
        //belongs to the descriptor that resolved it, one per database. Held weakly on that descriptor,
        //which refers to the command builder that described it: the readers go when it does.
        private static readonly ConditionalWeakTable<TableDescriptor, ConcurrentDictionary<Type, object>> HandledRowReaders = new();

        public static async Task<List<T>> Read<T>(this DbDataReader reader, TableDescriptor tableDescriptor)
        {
            if (!reader.HasRows)
                return [];

            try
            {
                var rowReader = GetRowReader<T>(tableDescriptor);

                //Resolved once, before the loop: the ordinals are a property of the result set, not of
                //the row.
                var ordinals = rowReader.GetOrdinals(reader);

                //The rows are gathered in arrays of the pool, so that the list is made once, at its
                //final size, and nothing large is allocated to be thrown away.
                var rows = ArrayPool<T>.Shared.Rent(16);
                try
                {
                    var count = 0;
                    while (reader.Read())
                    {
                        if (count == rows.Length)
                            rows = Grow(rows);
                        rows[count++] = rowReader.Read(reader, ordinals);
                    }

                    var list = new List<T>(count);
                    list.AddRange(rows.AsSpan(0, count));
                    return list;
                }
                finally
                {
                    //Cleared: the pool must not keep the rows alive, nor hand them to who rents next.
                    ArrayPool<T>.Shared.Return(rows, clearArray: true);
                }
            }
            finally
            {
                await reader.CloseAsync();
            }
        }

        private static T[] Grow<T>(T[] rows)
        {
            var larger = ArrayPool<T>.Shared.Rent(rows.Length * 2);
            rows.AsSpan().CopyTo(larger);
            ArrayPool<T>.Shared.Return(rows, clearArray: true);
            return larger;
        }

        public static async Task<T?> ReadSingle<T>(this DbDataReader reader, TableDescriptor tableDescriptor)
        {
            if (!reader.HasRows)
                return default;

            try
            {
                var rowReader = GetRowReader<T>(tableDescriptor);
                var ordinals = rowReader.GetOrdinals(reader);
                reader.Read();
                return rowReader.Read(reader, ordinals);
            }
            finally
            {
                await reader.CloseAsync();
            }
        }

        /// <summary>
        ///     The reader that turns a row into a <typeparamref name="T"/>, for code that walks a
        ///     <see cref="DbDataReader"/> itself (streaming, several result sets). Cached per type, and
        ///     per descriptor when a column has a type handler, the type is configured in code or a
        ///     convention of its database changed what a read maps.
        ///
        ///     <para>
        ///     The reader the source generator wrote at build time when there is one, otherwise one
        ///     built at run time from the descriptor (see <see cref="DbRowReader{T}.IsGenerated"/>).
        ///     Neither needs a compiler at run time.
        ///     </para>
        /// </summary>
        /// <exception cref="DatabaseException">A mapped property cannot be filled by a read.</exception>
        public static DbRowReader<T> GetRowReader<T>(TableDescriptor tableDescriptor)
        {
            ArgumentNullException.ThrowIfNull(tableDescriptor);

            if (tableDescriptor.HasTypeHandler || tableDescriptor.IsConfiguredInCode || tableDescriptor.IsChangedByConvention)
            {
                //A descriptor of another table reads as the one it was made from does, and there is no
                //end to the table names a program can make up.
                var mapping = tableDescriptor.Origin ?? tableDescriptor;
                return GetOrCreate<T>(HandledRowReaders.GetValue(mapping, static _ => new()), mapping);
            }

            return GetOrCreate<T>(RowReaders, tableDescriptor);
        }

        private static DbRowReader<T> GetOrCreate<T>(ConcurrentDictionary<Type, object> cache, TableDescriptor tableDescriptor)
        {
            if (cache.TryGetValue(typeof(T), out var cached))
                return (DbRowReader<T>)cached;

            EnsureReadable<T>(tableDescriptor);
            return (DbRowReader<T>)cache.GetOrAdd(typeof(T), _ => CreateRowReader<T>(tableDescriptor));
        }

        private static DbRowReader<T> CreateRowReader<T>(TableDescriptor tableDescriptor)
        {
            if (!AppContext.TryGetSwitch(DisableGeneratedReadersSwitch, out var disabled) || !disabled)
            {
                var generated = GeneratedDbReaders.Find<T>();
                if (generated is not null && generated.Shape == RuntimeRowReader.Shape(tableDescriptor))
                    return new DbRowReader<T>(generated.ColumnNames, generated.Read, Handlers(tableDescriptor, generated.ColumnNames), isGenerated: true);
            }

            return RuntimeRowReader.Create<T>(tableDescriptor);
        }

        //The handlers a generated reader is given, in the order of its own columns, which need not be
        //the descriptor's. Null when no column has one.
        private static object?[]? Handlers(TableDescriptor tableDescriptor, string[] columnNames)
        {
            if (!tableDescriptor.HasTypeHandler)
                return null;

            return Array.ConvertAll(columnNames, object? (name) => tableDescriptor.Columns.FirstOrDefault(c => c.Name == name)?.TypeHandler);
        }

        /// <summary>
        ///     A read fills the entity through its setters, so a mapped property needs a public one (an
        ///     init accessor counts). A get-only property used to fail with a compiler error about code
        ///     the caller never wrote, on the first read. Insert still writes such a property, so only
        ///     the reader refuses it.
        /// </summary>
        private static void EnsureReadable<T>(TableDescriptor tableDescriptor)
        {
            foreach (var column in tableDescriptor.Columns)
            {
                var property = column.Property;
                if (property.SetMethod is not { IsPublic: true })
                    throw new DatabaseException($"{typeof(T).Name}.{property.Name} has no public setter, so a read cannot fill it. Mark it [Ignore] if it is not a column, or give it a setter.");
                if (property.SetMethod.IsStatic || property.GetIndexParameters().Length > 0)
                    throw new DatabaseException($"{typeof(T).Name}.{property.Name} is static or an indexer, so a read cannot fill it. Mark it [Ignore].");
            }
        }
    }
}
