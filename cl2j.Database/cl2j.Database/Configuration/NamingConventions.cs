using System.Text;

namespace cl2j.Database.Configuration
{
    /// <summary>
    ///     Naming rules to write a convention with:
    ///     <c>c.ColumnName(p => NamingConventions.SnakeCase(p.Name))</c>.
    /// </summary>
    public static class NamingConventions
    {
        /// <summary>
        ///     The name in snake case: <c>CustomerId</c> gives <c>customer_id</c>, <c>HTTPServer</c>
        ///     <c>http_server</c> and <c>Address2Line</c> <c>address2_line</c>. An underscore goes before
        ///     an upper-case letter that follows a lower-case letter or a digit, or that follows an
        ///     upper-case letter and precedes a lower-case one, and the result is lower-cased with the
        ///     invariant culture. A name already in snake case is returned as it is, and an empty one
        ///     stays empty.
        /// </summary>
        /// <exception cref="ArgumentNullException"><paramref name="name"/> is null.</exception>
        public static string SnakeCase(string name)
        {
            ArgumentNullException.ThrowIfNull(name);

            var result = new StringBuilder(name.Length + 4);
            for (var i = 0; i < name.Length; i++)
            {
                var current = name[i];
                if (i > 0 && char.IsUpper(current) && StartsWord(name, i))
                    result.Append('_');
                result.Append(char.ToLowerInvariant(current));
            }

            return result.ToString();
        }

        //For an upper-case letter that is not the first one.
        private static bool StartsWord(string name, int index)
        {
            var previous = name[index - 1];
            return char.IsLower(previous)
                || char.IsDigit(previous)
                //The last capital of an acronym is the first letter of the word that follows it.
                || (char.IsUpper(previous) && index + 1 < name.Length && char.IsLower(name[index + 1]));
        }
    }
}
