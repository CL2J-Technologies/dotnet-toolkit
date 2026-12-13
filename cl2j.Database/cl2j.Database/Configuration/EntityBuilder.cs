using System.Linq.Expressions;
using System.Reflection;
using cl2j.Database.Descriptors;

namespace cl2j.Database.Configuration
{
    /// <summary>
    ///     Describes how <typeparamref name="T"/> is stored on one database, in code, for a class that
    ///     cannot carry the cl2j attributes. Given to the action of <c>Entity&lt;T&gt;</c>.
    ///
    ///     <para>
    ///     Each setting given here wins over the attribute that gives the same one, which wins over
    ///     the default; a setting left out keeps the attribute's. Several <c>Entity&lt;T&gt;</c> calls
    ///     for the same type and database add up, and the last one wins for a setting.
    ///     </para>
    /// </summary>
    /// <typeparam name="T">The entity.</typeparam>
    public sealed class EntityBuilder<T> where T : class
    {
        private readonly EntityConfiguration configuration;

        internal EntityBuilder(EntityConfiguration configuration)
        {
            this.configuration = configuration;
        }

        /// <summary>
        ///     Names the table <typeparamref name="T"/> lives in on this database, in place of the one
        ///     its <c>[Table]</c> or its own name gives. Not together with <c>MapTable</c> for the same
        ///     type and database. As with <c>MapTable</c>, a foreign key a <c>[ForeignKey]</c> names
        ///     is renamed in this table, so that another table made from the type on the same server
        ///     can have its own; one given with <see cref="ColumnBuilder{T}.ForeignKey"/> keeps its name.
        /// </summary>
        /// <param name="name">The name of the table, as one identifier: a dot is part of it. It is quoted, whatever it holds.</param>
        /// <param name="schema">Its schema; <c>null</c> for the default one of the server. The schema of <c>[Table]</c> is not kept.</param>
        /// <returns>This builder.</returns>
        /// <exception cref="ArgumentException">The name is blank, or a schema is given and is blank.</exception>
        public EntityBuilder<T> Table(string name, string? schema = null)
        {
            configuration.Table = TableName.Create(name, schema);
            return this;
        }

        /// <summary>
        ///     Makes a property a key, and a column even if it carries <c>[Ignore]</c>. Called for
        ///     several properties, it makes a composite key, in the order the properties are declared.
        ///     The keys the attributes declare stay keys, and the <c>Id</c> convention applies only
        ///     when neither the code nor the attributes declare one.
        /// </summary>
        /// <typeparam name="TKey">The type of the property.</typeparam>
        /// <param name="property">The property, as <c>x =&gt; x.Id</c>.</param>
        /// <returns>
        ///     A builder to say where the value of the key comes from. Without a call to it, the key
        ///     keeps what its attribute declares, else the default of its type: the server for a single
        ///     <c>int</c>, <c>long</c> or <c>Guid</c> (by default; see
        ///     <c>RelationalCommandBuilder.IsServerSuppliedType</c> and <c>HasIdentityReadBack</c>),
        ///     the caller for any other.
        /// </returns>
        /// <exception cref="ArgumentException">The expression is not a direct access to a public readable property of <typeparamref name="T"/>.</exception>
        public KeyBuilder<T, TKey> Key<TKey>(Expression<Func<T, TKey>> property)
        {
            var column = Configure(property);
            column.Included = true;
            column.IsKey = true;
            return new KeyBuilder<T, TKey>(column);
        }

        /// <summary>
        ///     Maps a property to a column, even if it carries <c>[Ignore]</c>, and returns a builder of
        ///     its settings.
        /// </summary>
        /// <typeparam name="TProperty">The type of the property.</typeparam>
        /// <param name="property">The property, as <c>x =&gt; x.Name</c>.</param>
        /// <returns>A builder of the settings of the column.</returns>
        /// <exception cref="ArgumentException">The expression is not a direct access to a public readable property of <typeparamref name="T"/>.</exception>
        public ColumnBuilder<T> Column<TProperty>(Expression<Func<T, TProperty>> property)
        {
            var column = Configure(property);
            column.Included = true;
            return new ColumnBuilder<T>(column);
        }

        /// <summary>Leaves a property out of the table, even if it carries <c>[Column]</c>.</summary>
        /// <typeparam name="TProperty">The type of the property.</typeparam>
        /// <param name="property">The property, as <c>x =&gt; x.Total</c>.</param>
        /// <returns>This builder.</returns>
        /// <exception cref="ArgumentException">The expression is not a direct access to a public readable property of <typeparamref name="T"/>.</exception>
        public EntityBuilder<T> Ignore<TProperty>(Expression<Func<T, TProperty>> property)
        {
            Configure(property).Included = false;
            return this;
        }

        private ColumnConfiguration Configure<TProperty>(Expression<Func<T, TProperty>> property)
            => configuration.Column(PropertyOf(property).Name);

        //x => x.Property, and nothing else: no conversion, no chain, no field, no method.
        private static PropertyInfo PropertyOf<TProperty>(Expression<Func<T, TProperty>> property)
        {
            ArgumentNullException.ThrowIfNull(property);

            if (property.Body is MemberExpression { Member: PropertyInfo info } member
                && member.Expression == property.Parameters[0]
                && info.GetGetMethod() is not null)
                return info;

            throw new ArgumentException($"'{property}' is not a direct access to a public readable property of {typeof(T).Name}, such as x => x.Name.", nameof(property));
        }
    }
}
