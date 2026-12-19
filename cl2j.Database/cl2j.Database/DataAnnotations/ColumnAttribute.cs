using cl2j.Database.Keys;

namespace cl2j.Database.DataAnnotations
{
    [AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
    public class ColumnAttribute : Attribute
    {
        /// <summary>
        ///     The name of the column the property is mapped to.
        /// </summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>
        ///     The database provider specific data type of the column the property is mapped to.
        /// </summary>
        public string TypeName { get; set; } = string.Empty;

        /// <summary>
        ///     Maximum allowable length of the data.
        /// </summary>
        public int Length { get; set; }

        /// <summary>
        ///     Number of decimals.
        /// </summary>
        public int Decimals { get; set; }

        /// <summary>
        ///     Whether the column is part of the primary key. It says nothing about who supplies the
        ///     value, which follows from the rest of the declaration (see <see cref="KeySource"/>):
        ///     left alone, a single <c>int</c> or <c>long</c> key is a server identity, written back
        ///     on the entity on insert, a single <c>Guid</c> key a server default, and any other key,
        ///     or a part of a composite key, is supplied by the caller and sent as set. Which types
        ///     of key the server supplies, and which it reads back, are so by default; see
        ///     <c>RelationalCommandBuilder.IsServerSuppliedType</c> and <c>HasIdentityReadBack</c>.
        ///     A key the library generates is declared with <see cref="KeyGenerator"/>.
        /// </summary>
        public bool IsKey { get; set; }

        /// <summary>
        ///     Indicate that a property, field is required.
        /// </summary>
        public bool Required { get; set; }

        /// <summary>
        ///     Indicate that the property is serialized as a JSON.
        /// </summary>
        public bool Json { get; set; }

        /// <summary>
        ///     The property default value
        /// </summary>
        public string? Default { get; set; } = "";

        /// <summary>
        ///     Who supplies the value of the key: the server, a key generator or the caller. Setting it
        ///     makes the column a key. <see cref="Keys.KeySource.Default"/> leaves it to the rest of the
        ///     declaration: a key that names a <see cref="KeyGenerator"/> is generated, a single
        ///     <c>int</c>, <c>long</c> or <c>Guid</c> key comes from the server (by default; see
        ///     <c>RelationalCommandBuilder.IsServerSuppliedType</c> and <c>HasIdentityReadBack</c>),
        ///     any other key from the caller.
        /// </summary>
        public KeySource KeySource { get; set; }

        /// <summary>
        ///     The <see cref="IKeyGenerator"/> of the key, made with its public parameterless
        ///     constructor, once per database and generator type; it is never taken from the service
        ///     provider (a generator that needs services is named in code, with
        ///     <c>Entity&lt;T&gt;().Key(...).Generated&lt;TGenerator&gt;()</c>). Its <c>KeyType</c> is
        ///     the type of the property, or the type the property's type handler stores. Setting it
        ///     makes the column a key, generated unless <see cref="KeySource"/> is
        ///     <see cref="Keys.KeySource.Caller"/>, where it only serves <c>NewKey</c>. The instance is
        ///     shared by every entity of the database that names the type on an attribute. An entity
        ///     configured in code with <c>Generated&lt;TGenerator&gt;()</c> gets its own instance. It
        ///     serves operations from several threads at once: it must be thread-safe.
        /// </summary>
        public Type? KeyGenerator { get; set; }
    }
}
