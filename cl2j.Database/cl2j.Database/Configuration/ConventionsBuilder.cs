using System.Reflection;

namespace cl2j.Database.Configuration
{
    /// <summary>
    ///     The rules that apply to every class of one database, given to
    ///     <see cref="DatabaseExtensions.Conventions"/>. What an attribute or <c>Entity&lt;T&gt;</c>
    ///     says wins over a rule, and a rule wins over the default. A later setting replaces an
    ///     earlier one.
    /// </summary>
    public sealed class ConventionsBuilder
    {
        private readonly ModelConventions conventions;

        internal ConventionsBuilder(ModelConventions conventions) => this.conventions = conventions;

        /// <summary>
        ///     Names the table of a type that neither <c>MapTable</c>, <c>Entity&lt;T&gt;().Table</c> nor
        ///     a <c>[Table]</c> with a name names. The table is in the default schema of the server.
        /// </summary>
        /// <param name="name">The name of the table of a type.</param>
        public ConventionsBuilder TableName(Func<Type, string> name)
        {
            ArgumentNullException.ThrowIfNull(name);
            conventions.TableName = name;
            return this;
        }

        /// <summary>
        ///     Names the column of a property that neither <c>Entity&lt;T&gt;().Column(...).Name</c> nor
        ///     <c>[Column(Name)]</c> names.
        /// </summary>
        /// <param name="name">The name of the column of a property.</param>
        public ConventionsBuilder ColumnName(Func<PropertyInfo, string> name)
        {
            ArgumentNullException.ThrowIfNull(name);
            conventions.ColumnName = name;
            return this;
        }
    }
}
