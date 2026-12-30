using cl2j.Database.CommandBuilders;

namespace cl2j.Database.Descriptors
{
    /// <summary>Names the parameter of each column of a type, once, when the type is described.</summary>
    internal static class ParameterNaming
    {
        //Leaves room for a suffix in the 128 characters SqlClient allows, the @ included.
        private const int LongestReplaced = 100;

        public static void Assign(IReadOnlyList<ColumnDescriptor> columns, Func<string, bool> isName, StringComparer comparer)
        {
            var taken = new HashSet<string>(comparer);
            var renamed = new List<ColumnDescriptor>();

            //A column whose name serves takes it first, so that no replaced name can claim it.
            foreach (var column in columns)
            {
                column.KeepsName = isName(column.Name);
                if (!column.KeepsName || !taken.Add(column.Name))
                    renamed.Add(column);
            }

            foreach (var column in renamed)
            {
                var plain = Plain(column.Name);
                var name = plain;
                for (var suffix = 2; !taken.Add(name); ++suffix)
                    name = $"{plain}_{suffix}";

                column.ParameterName = name;
            }

            //After every column has its name, so that no name of a column is taken from it.
            foreach (var column in columns)
            {
                var plain = Plain(UpsertDescriptor.SearchPrefix + column.ParameterName);
                var name = plain;
                for (var suffix = 2; !taken.Add(name); ++suffix)
                    name = $"{plain}_{suffix}";

                column.SearchName = name;
            }
        }

        /// <summary>
        ///     What at least one of the drivers of the library reads as a name: the rule of a
        ///     provider that gives none.
        /// </summary>
        public static bool IsReadByAKnownDriver(string name)
            => name.Length > 0 && name[0] != '@' && !char.IsWhiteSpace(name[0])
                && name.All(c => !char.IsAscii(c) || char.IsAsciiLetterOrDigit(c) || c is '_' or '$' or '#' or '.' or '@');

        //ASCII letters, digits and underscores, which every driver reads.
        private static string Plain(string name)
            => string.Create(Math.Min(name.Length, LongestReplaced), name, static (characters, source) =>
            {
                for (var i = 0; i < characters.Length; ++i)
                    characters[i] = char.IsAsciiLetterOrDigit(source[i]) ? source[i] : '_';
            });
    }
}
