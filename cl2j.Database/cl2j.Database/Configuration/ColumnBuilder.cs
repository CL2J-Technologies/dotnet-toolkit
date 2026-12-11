using cl2j.Database.Descriptors;

namespace cl2j.Database.Configuration
{
    /// <summary>
    ///     The settings of one column of <typeparamref name="T"/>, given in code. Each wins over the
    ///     member of <c>[Column]</c> or <c>[ForeignKey]</c> that gives the same setting; a setting left
    ///     out keeps the attribute's. Returned by <see cref="EntityBuilder{T}.Column{TProperty}"/>.
    /// </summary>
    /// <typeparam name="T">The entity.</typeparam>
    public sealed class ColumnBuilder<T> where T : class
    {
        private readonly ColumnConfiguration column;

        internal ColumnBuilder(ColumnConfiguration column)
        {
            this.column = column;
        }

        /// <summary>The name of the column, in place of the property's.</summary>
        /// <param name="name">The name, as one identifier. It is quoted, whatever it holds.</param>
        /// <returns>This builder.</returns>
        /// <exception cref="ArgumentException">The name is blank.</exception>
        public ColumnBuilder<T> Name(string name)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            column.Name = name;
            return this;
        }

        /// <summary>
        ///     The column type <c>CREATE TABLE</c> declares, written as given, length and precision
        ///     included, in place of the one the provider chooses.
        /// </summary>
        /// <param name="typeName">The type, such as <c>nvarchar(80)</c>.</param>
        /// <returns>This builder.</returns>
        /// <exception cref="ArgumentException">The type is blank.</exception>
        public ColumnBuilder<T> TypeName(string typeName)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(typeName);
            column.TypeName = typeName;
            return this;
        }

        /// <summary>The maximum length of the column, or the precision of a decimal; 0 for none.</summary>
        /// <param name="length">The length.</param>
        /// <returns>This builder.</returns>
        /// <exception cref="ArgumentOutOfRangeException">The length is negative.</exception>
        public ColumnBuilder<T> Length(int length)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(length);
            column.Length = length;
            return this;
        }

        /// <summary>The scale of a decimal column.</summary>
        /// <param name="decimals">The number of decimals.</param>
        /// <returns>This builder.</returns>
        /// <exception cref="ArgumentOutOfRangeException">The number is negative.</exception>
        public ColumnBuilder<T> Decimals(int decimals)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(decimals);
            column.Decimals = decimals;
            return this;
        }

        /// <summary>Whether the column refuses NULL.</summary>
        /// <param name="required"><c>false</c> to allow NULL where the attribute refuses it.</param>
        /// <returns>This builder.</returns>
        public ColumnBuilder<T> Required(bool required = true)
        {
            column.Required = required;
            return this;
        }

        /// <summary>Whether the property is stored as its JSON text.</summary>
        /// <param name="json"><c>false</c> to store it as itself where the attribute says JSON.</param>
        /// <returns>This builder.</returns>
        public ColumnBuilder<T> Json(bool json = true)
        {
            column.Json = json;
            return this;
        }

        /// <summary>The default <c>CREATE TABLE</c> declares for the column.</summary>
        /// <param name="value">The default, as SQL, such as <c>'none'</c> or <c>0</c>.</param>
        /// <returns>This builder.</returns>
        /// <exception cref="ArgumentException">The default is blank.</exception>
        public ColumnBuilder<T> Default(string value)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            column.Default = value;
            return this;
        }

        /// <summary>The foreign key <c>CREATE TABLE</c> declares for the column, in place of its <c>[ForeignKey]</c>.</summary>
        /// <param name="name">The name of the constraint.</param>
        /// <param name="referenceTable">The table the column references.</param>
        /// <param name="referenceField">The column of <paramref name="referenceTable"/> it references.</param>
        /// <param name="referenceSchema">The schema of <paramref name="referenceTable"/>; <c>null</c> for none.</param>
        /// <returns>This builder.</returns>
        /// <exception cref="ArgumentException">A name is blank, or a schema is given and is blank.</exception>
        public ColumnBuilder<T> ForeignKey(string name, string referenceTable, string referenceField, string? referenceSchema = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            ArgumentException.ThrowIfNullOrWhiteSpace(referenceTable);
            ArgumentException.ThrowIfNullOrWhiteSpace(referenceField);
            if (referenceSchema is not null)
                ArgumentException.ThrowIfNullOrWhiteSpace(referenceSchema);

            column.ForeignKey = new ColumnForeignKey(name, referenceTable, referenceField, referenceSchema);
            return this;
        }
    }
}
