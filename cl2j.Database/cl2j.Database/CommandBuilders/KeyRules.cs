using cl2j.Database.Descriptors;
using cl2j.Database.Helpers;
using cl2j.Database.Keys;

namespace cl2j.Database.CommandBuilders
{
    /// <summary>
    ///     Which keys the server supplies and which are read back. A
    ///     <see cref="RelationalCommandBuilder"/> says it for itself; the defaults here are also the
    ///     rules of a formatter or a command builder that is not one.
    /// </summary>
    internal static class KeyRules
    {
        /// <summary><c>RelationalCommandBuilder.IsServerSuppliedType</c>, not overridden.</summary>
        internal static bool IsServerSuppliedByDefault(Type storedType)
            => storedType == Types.TypeInt || storedType == Types.TypeLong || storedType == Types.TypeGuid;

        /// <summary>
        ///     Whether a key the server supplies comes from a column default rather than an identity:
        ///     one stored as a <c>Guid</c> or a string, nullable or not. Both the declaration of such a
        ///     key and what is read back by default follow this.
        /// </summary>
        internal static bool IsDeclaredWithColumnDefault(ColumnDescriptor column)
        {
            var stored = Nullable.GetUnderlyingType(column.StoredType) ?? column.StoredType;
            return stored == Types.TypeGuid || stored == Types.TypeString;
        }

        /// <summary><c>RelationalCommandBuilder.HasIdentityReadBack</c>, not overridden.</summary>
        internal static bool IsReadBackByDefault(ColumnDescriptor column)
            => column.KeySource == KeySource.Server && !IsDeclaredWithColumnDefault(column);

        /// <summary>
        ///     The key an insert reads back, or <c>null</c> when there is none: only a key the server
        ///     supplies is asked about.
        /// </summary>
        /// <param name="table">The table inserted into.</param>
        /// <param name="formatter">The formatter the table was described with, whose rules apply.</param>
        internal static ColumnDescriptor? ReadBackKey(TableDescriptor table, IDatabaseFormatter formatter)
        {
            //Decided once per descriptor: asked again on every insert otherwise.
            var known = table.KnownReadBack;
            if (known is null || !ReferenceEquals(known.Formatter, formatter))
            {
                Func<ColumnDescriptor, bool> readBack = formatter is RelationalCommandBuilder builder ? builder.HasIdentityReadBack : IsReadBackByDefault;
                table.KnownReadBack = known = new(formatter, table.Keys.FirstOrDefault(key => key.KeySource == KeySource.Server && readBack(key)));
            }

            return known.Key;
        }
    }
}
