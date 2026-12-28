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

        /// <summary>
        ///     Makes the key of a type that declares none, in code or by attribute, out of the mapped
        ///     properties <paramref name="isKey"/> matches: a composite key when there are several, in
        ///     declaration order. Each gets the default source of its type. It replaces the built-in
        ///     rule on a property named <c>Id</c> for this database.
        /// </summary>
        /// <param name="isKey">True for a property that is part of the key of its type.</param>
        public ConventionsBuilder Key(Func<PropertyInfo, bool> isKey)
        {
            ArgumentNullException.ThrowIfNull(isKey);
            conventions.Key = isKey;
            return this;
        }

        /// <summary>
        ///     The length of a column stored as a <c>string</c> that declares none, is not JSON and
        ///     names no <c>TypeName</c>. It then behaves as <c>[Column(Length = ...)]</c> would.
        /// </summary>
        /// <param name="length">The length, at least 1.</param>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="length"/> is below 1.</exception>
        public ConventionsBuilder DefaultStringLength(int length)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(length, 1);
            conventions.DefaultStringLength = length;
            return this;
        }
    }
}
