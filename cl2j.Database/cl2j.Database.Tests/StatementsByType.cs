using cl2j.Database.CommandBuilders;
using cl2j.Database.Descriptors;

namespace cl2j.Database
{
    /// <summary>
    ///     The statements of a type in its default table, for the tests: the command builder describes
    ///     the type and writes the statement from the descriptor.
    /// </summary>
    public static class StatementsByType
    {
        public static TextStatement TableExistsStatement(this ICommandBuilder builder, Type type)
            => Relational(builder).GetTableExistsStatement(Describe(builder, type));

        public static TextStatement DropTableStatement(this ICommandBuilder builder, Type type)
            => Relational(builder).GetDropTableStatement(Describe(builder, type));

        public static TextStatement CreateTableStatement(this ICommandBuilder builder, Type type)
            => Relational(builder).GetCreateTableStatement(Describe(builder, type));

        public static TextStatement InsertStatement(this ICommandBuilder builder, Type type)
            => Relational(builder).GetInsertStatement(Describe(builder, type));

        public static TextStatement UpdateStatement(this ICommandBuilder builder, Type type)
            => Relational(builder).GetUpdateStatement(Describe(builder, type));

        public static TextStatement UpdateColumnStatement(this ICommandBuilder builder, Type type, string columnName)
            => Relational(builder).GetUpdateColumnStatement(Describe(builder, type), columnName);

        public static TextStatement DeleteStatement(this ICommandBuilder builder, Type type)
            => Relational(builder).GetDeleteStatement(Describe(builder, type));

        public static TextStatement QueryStatement(this ICommandBuilder builder, Type type)
            => Relational(builder).GetQueryStatement(Describe(builder, type));

        public static TextStatement QueryStatement(this ICommandBuilder builder, Type type, Type paramType)
            => Relational(builder).GetQueryStatement(Describe(builder, type), paramType);

        public static TextStatement QueryByKeyStatement(this ICommandBuilder builder, Type type)
            => Relational(builder).GetQueryByKeyStatement(Describe(builder, type));

        public static TextStatement QueryByKeysStatement(this ICommandBuilder builder, Type type, IEnumerable<object> values)
            => Relational(builder).GetQueryByKeysStatement(Describe(builder, type), values);

        private static RelationalCommandBuilder Relational(ICommandBuilder builder) => (RelationalCommandBuilder)builder;

        private static TableDescriptor Describe(ICommandBuilder builder, Type type)
            => TableDescriptorFactory.Create(type, builder.DatabaseFormatter);
    }
}
