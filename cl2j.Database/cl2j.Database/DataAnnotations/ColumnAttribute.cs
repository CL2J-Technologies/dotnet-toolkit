using System.Runtime.CompilerServices;
using cl2j.Database.Keys;

namespace cl2j.Database.DataAnnotations
{
    /// <summary>
    ///     The settings of a column, declared on its property. The attribute a described column
    ///     carries (<c>ColumnDescriptor.ColumnAttribute</c>, and the one the provider hooks receive)
    ///     is shared by every statement of the database: it is frozen, and writing to one of the
    ///     settings below throws <see cref="InvalidOperationException"/>. An attribute read from a
    ///     property by reflection is a new object each time and stays writable. A setting that a
    ///     class derived from this one adds is not covered.
    /// </summary>
    [AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
    public class ColumnAttribute : Attribute
    {
        private bool frozen;

        //Called by the descriptor factory when it builds a column, once: the cost is paid at
        //description time. A read is a plain field read; only a write checks the flag.
        internal ColumnAttribute Freeze()
        {
            frozen = true;
            return this;
        }

        private void Write<T>(ref T field, T value, [CallerMemberName] string setting = "")
        {
            if (frozen)
                throw new InvalidOperationException($"{setting}: the attribute of a described column is shared by every statement of the database and cannot be changed.");

            field = value;
        }

        private string name = string.Empty;
        private string typeName = string.Empty;
        private int length;
        private int decimals;
        private bool isKey;
        private bool required;
        private bool json;
        private string? defaultValue = "";
        private KeySource keySource;
        private Type? keyGenerator;
        private string? keyPrefix;
        private KeyOrdering keyOrdering;

        /// <summary>
        ///     The name of the column the property is mapped to.
        /// </summary>
        public string Name
        {
            get => name;
            set => Write(ref name, value);
        }

        /// <summary>
        ///     The database provider specific data type of the column the property is mapped to.
        /// </summary>
        public string TypeName
        {
            get => typeName;
            set => Write(ref typeName, value);
        }

        /// <summary>
        ///     Maximum allowable length of the data.
        /// </summary>
        public int Length
        {
            get => length;
            set => Write(ref length, value);
        }

        /// <summary>
        ///     Number of decimals.
        /// </summary>
        public int Decimals
        {
            get => decimals;
            set => Write(ref decimals, value);
        }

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
        public bool IsKey
        {
            get => isKey;
            set => Write(ref isKey, value);
        }

        /// <summary>
        ///     Indicate that a property, field is required.
        /// </summary>
        public bool Required
        {
            get => required;
            set => Write(ref required, value);
        }

        /// <summary>
        ///     Indicate that the property is serialized as a JSON.
        /// </summary>
        public bool Json
        {
            get => json;
            set => Write(ref json, value);
        }

        /// <summary>
        ///     The property default value
        /// </summary>
        public string? Default
        {
            get => defaultValue;
            set => Write(ref defaultValue, value);
        }

        /// <summary>
        ///     Who supplies the value of the key: the server, a key generator or the caller. Setting it
        ///     makes the column a key. <see cref="Keys.KeySource.Default"/> leaves it to the rest of the
        ///     declaration: a key that names a <see cref="KeyGenerator"/> is generated, a single
        ///     <c>int</c>, <c>long</c> or <c>Guid</c> key comes from the server (by default; see
        ///     <c>RelationalCommandBuilder.IsServerSuppliedType</c> and <c>HasIdentityReadBack</c>),
        ///     any other key from the caller.
        /// </summary>
        public KeySource KeySource
        {
            get => keySource;
            set => Write(ref keySource, value);
        }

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
        public Type? KeyGenerator
        {
            get => keyGenerator;
            set => Write(ref keyGenerator, value);
        }

        /// <summary>
        ///     The key is a string made of this prefix and 32 hexadecimal digits, generated: a
        ///     <see cref="PrefixedStringKeyGenerator"/>, which is what 6.x made for a prefix. Setting it
        ///     makes the column a key, generated unless <see cref="KeySource"/> is
        ///     <see cref="Keys.KeySource.Caller"/>, where it only serves <c>NewKey</c>. An empty prefix
        ///     gives the 32 digits alone. The prefix and the digits have to fit <see cref="Length"/>
        ///     (checked when the table is described). It cannot be declared with
        ///     <see cref="KeyGenerator"/>, with <see cref="Keys.KeySource.Server"/>, or on a key that is
        ///     not a string. <see cref="KeyOrdering"/> says how the digits are made.
        /// </summary>
        public string? KeyPrefix
        {
            get => keyPrefix;
            set => Write(ref keyPrefix, value);
        }

        /// <summary>
        ///     How the digits after <see cref="KeyPrefix"/> are made: in time order (the default), or at
        ///     random as 6.x made them. Declaring it without a <see cref="KeyPrefix"/> is refused.
        /// </summary>
        public KeyOrdering KeyOrdering
        {
            get => keyOrdering;
            set => Write(ref keyOrdering, value);
        }
    }
}
