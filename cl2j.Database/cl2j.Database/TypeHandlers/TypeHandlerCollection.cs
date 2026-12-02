using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;

namespace cl2j.Database.TypeHandlers
{
    /// <summary>The type handlers of one database. It does not change once the database is built.</summary>
    [SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "It is a set of handlers looked up by type; nothing enumerates or changes it.")]
    public sealed class TypeHandlerCollection
    {
        private readonly FrozenDictionary<Type, TypeHandler> handlers;

        internal TypeHandlerCollection(IEnumerable<TypeHandler> handlers)
        {
            this.handlers = handlers.ToFrozenDictionary(h => h.ClrType);
        }

        /// <summary>
        ///     The handler of <paramref name="type"/>, or of the type it wraps when it is a
        ///     <see cref="Nullable{T}"/>; <c>null</c> when there is none.
        /// </summary>
        public TypeHandler? Find(Type type)
        {
            ArgumentNullException.ThrowIfNull(type);

            return handlers.GetValueOrDefault(Nullable.GetUnderlyingType(type) ?? type);
        }
    }
}
