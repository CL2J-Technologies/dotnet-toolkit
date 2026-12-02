using System.Collections.Frozen;

namespace cl2j.Database.Helpers
{
    /// <summary>
    ///     The types every provider declares a column for without help, enums apart. The generated
    ///     reader reads these itself, so a column of one of them with a type handler is read by the
    ///     run-time reader.
    /// </summary>
    internal static class BuiltInTypes
    {
        private static readonly FrozenSet<Type> All = new[]
        {
            Types.TypeBool,
            Types.TypeByte,
            Types.TypeShort,
            Types.TypeInt,
            Types.TypeLong,
            Types.TypeFloat,
            Types.TypeDouble,
            Types.TypeDecimal,
            Types.TypeGuid,
            Types.TypeString,
            Types.TypeChar,
            Types.TypeByteArray,
            Types.TypeDateTime,
            Types.TypeDateTimeOffset,
            Types.TypeDateOnly,
            Types.TypeTimeOnly,
            Types.TypeTimeSpan,
        }.ToFrozenSet();

        public static bool Contains(Type type) => All.Contains(type);
    }
}
