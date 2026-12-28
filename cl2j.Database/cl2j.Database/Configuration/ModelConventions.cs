using System.Reflection;

namespace cl2j.Database.Configuration
{
    /// <summary>What <c>Conventions</c> recorded for one database.</summary>
    internal sealed class ModelConventions
    {
        public Func<Type, string>? TableName { get; set; }

        public Func<PropertyInfo, string>? ColumnName { get; set; }

        public Func<PropertyInfo, bool>? Key { get; set; }

        public int? DefaultStringLength { get; set; }
    }
}
