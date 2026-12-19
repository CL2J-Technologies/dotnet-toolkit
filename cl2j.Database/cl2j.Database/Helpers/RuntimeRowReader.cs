using System.Data.Common;
using System.Linq.Expressions;
using System.Reflection;
using cl2j.Database.Descriptors;

namespace cl2j.Database.Helpers
{
    /// <summary>
    ///     The row reader for a type the source generator did not see: an entity declared in an assembly
    ///     built without the generator, a generic type, a type only known at run time. It is an
    ///     expression tree compiled once per type, so it needs no compiler at run time; where dynamic
    ///     code is not available (Native AOT) the runtime interprets the same tree.
    ///
    ///     <para>
    ///     It follows the generator column for column: the same typed getters for key and required
    ///     columns, the same DBNull handling for optional ones, and the conversions of
    ///     <see cref="DbReaderValues"/>. <see cref="Shape"/> is the mapping both sides describe, so a
    ///     generated reader built from another mapping is never used.
    ///     </para>
    /// </summary>
    internal static class RuntimeRowReader
    {
        private static readonly MethodInfo GetBoolean = ReaderMethod(nameof(DbDataReader.GetBoolean));
        private static readonly MethodInfo GetInt16 = ReaderMethod(nameof(DbDataReader.GetInt16));
        private static readonly MethodInfo GetInt32 = ReaderMethod(nameof(DbDataReader.GetInt32));
        private static readonly MethodInfo GetInt64 = ReaderMethod(nameof(DbDataReader.GetInt64));
        private static readonly MethodInfo GetDecimal = ReaderMethod(nameof(DbDataReader.GetDecimal));
        private static readonly MethodInfo GetDouble = ReaderMethod(nameof(DbDataReader.GetDouble));
        private static readonly MethodInfo GetGuid = ReaderMethod(nameof(DbDataReader.GetGuid));
        private static readonly MethodInfo GetString = ReaderMethod(nameof(DbDataReader.GetString));
        private static readonly MethodInfo GetDateTime = ReaderMethod(nameof(DbDataReader.GetDateTime));
        private static readonly MethodInfo GetValue = ReaderMethod(nameof(DbDataReader.GetValue));
        private static readonly MethodInfo IsDBNull = ReaderMethod(nameof(DbDataReader.IsDBNull));
        private static readonly MethodInfo ToGuid = ValuesMethod(nameof(DbReaderValues.ToGuid));
        private static readonly MethodInfo Json = typeof(DbReaderValues).GetMethod(nameof(DbReaderValues.Json))!;
        private static readonly MethodInfo Handled = ValuesMethod(nameof(DbReaderValues.Handled));
        private static readonly MethodInfo HandledNullable = ValuesMethod(nameof(DbReaderValues.HandledNullable));

        private static readonly Dictionary<Type, MethodInfo> Conversions = new()
        {
            [Types.TypeDateOnly] = ValuesMethod(nameof(DbReaderValues.ToDateOnly)),
            [Types.TypeTimeOnly] = ValuesMethod(nameof(DbReaderValues.ToTimeOnly)),
            [Types.TypeChar] = ValuesMethod(nameof(DbReaderValues.ToChar)),
            [Types.TypeByte] = ValuesMethod(nameof(DbReaderValues.ToByte)),
            [Types.TypeFloat] = ValuesMethod(nameof(DbReaderValues.ToSingle)),
            [Types.TypeDateTimeOffset] = ValuesMethod(nameof(DbReaderValues.ToDateTimeOffset)),
            [Types.TypeDateTime] = ValuesMethod(nameof(DbReaderValues.ToDateTime)),
        };

        private static readonly Dictionary<Type, MethodInfo> TypedGetters = new()
        {
            [Types.TypeBool] = GetBoolean,
            [Types.TypeShort] = GetInt16,
            [Types.TypeInt] = GetInt32,
            [Types.TypeLong] = GetInt64,
            [Types.TypeDecimal] = GetDecimal,
            [Types.TypeDouble] = GetDouble,
            [Types.TypeGuid] = GetGuid,
            [Types.TypeString] = GetString,
            [Types.TypeDateTime] = GetDateTime,
        };

        /// <summary>
        ///     The mapping a reader is built from, as text: every column's property, column name and
        ///     read mode, ordered by property name. The source generator writes the same text into the
        ///     reader it generates, from what it saw at build time; the two must be equal for the
        ///     generated reader to be used.
        /// </summary>
        public static string Shape(TableDescriptor tableDescriptor)
        {
            var columns = tableDescriptor.Columns
                .OrderBy(c => c.Property.Name, StringComparer.Ordinal)
                .Select(c => $"{c.Property.Name}={c.Name}:{Mode(c)}");
            return "1|" + string.Join("|", columns);
        }

        private static char Mode(ColumnDescriptor column)
        {
            if (column.Json)
                return 'J';
            //The generator reads an enum or a built-in type itself and never asks for a handler, so a
            //reader it wrote must not match one that has a handler. Checked here, once per column, so
            //that those without a handler are read with no extra test per row.
            if (column.TypeHandler is not null && IsReadByTheGenerator(column.Property.PropertyType))
                return 'H';
            return IsStrict(column) ? 'S' : 'O';
        }

        private static bool IsReadByTheGenerator(Type type)
        {
            var underlying = Nullable.GetUnderlyingType(type) ?? type;
            return underlying.IsEnum || BuiltInTypes.Contains(underlying);
        }

        //A required column, or a key without a key generator, is read through its typed getter,
        //without a DBNull check: a NULL there is a defect in the data, and it surfaces as the
        //provider's own exception. A key with a generator is read as an optional column, which is
        //what 6.7 did for AutoGeneratedKey and SelfGeneratedKey. EntityAnalyzer decides the same.
        private static bool IsStrict(ColumnDescriptor column)
            => column.Required || (column.KeySource is not null && column.KeyGenerator is null);

        public static DbRowReader<T> Create<T>(TableDescriptor tableDescriptor)
        {
            var columns = tableDescriptor.Columns;
            var reader = Expression.Parameter(typeof(DbDataReader), "reader");
            var ordinals = Expression.Parameter(typeof(int[]), "ordinals");
            //Unused here: this reader has its handlers compiled in.
            var handlers = Expression.Parameter(typeof(object[]), "handlers");

            var variables = new List<ParameterExpression>(columns.Count);
            var body = new List<Expression>(columns.Count + 1);
            var bindings = new List<MemberBinding>(columns.Count);

            //Every value is read before the entity is created, in column order, as the generated reader does.
            for (var i = 0; i < columns.Count; ++i)
            {
                var column = columns[i];
                var property = column.Property;
                var ordinal = Expression.ArrayIndex(ordinals, Expression.Constant(i));

                var value = Expression.Variable(property.PropertyType, "v" + i);
                variables.Add(value);
                body.Add(Expression.Assign(value, ReadColumn(reader, ordinal, column, variables, i)));
                bindings.Add(Expression.Bind(property, value));
            }

            body.Add(Expression.MemberInit(New(typeof(T)), bindings));

            var lambda = Expression.Lambda<Func<DbDataReader, int[], object?[]?, T>>(Expression.Block(typeof(T), variables, body), reader, ordinals, handlers);
            var names = columns.Select(c => c.Name).ToArray();
            return new DbRowReader<T>(names, lambda.Compile(), handlers: null, isGenerated: false);
        }

        private static NewExpression New(Type type)
        {
            if (type.IsValueType)
                return Expression.New(type);

            var constructor = type.GetConstructor(Type.EmptyTypes);
            if (constructor is null || type.IsAbstract)
                throw new Exceptions.DatabaseException($"{type.Name} has no public parameterless constructor, so a read cannot create it.");
            return Expression.New(constructor);
        }

        private static Expression ReadColumn(ParameterExpression reader, Expression ordinal, ColumnDescriptor column, List<ParameterExpression> variables, int index)
        {
            var type = column.Property.PropertyType;

            if (column.Json)
                return Expression.Call(Json.MakeGenericMethod(type), reader, ordinal);

            if (column.TypeHandler is { } handler)
            {
                var wrapped = Nullable.GetUnderlyingType(type);
                var read = wrapped is null ? Handled.MakeGenericMethod(type) : HandledNullable.MakeGenericMethod(wrapped);
                return Expression.Call(read, reader, ordinal, Expression.Constant(handler, typeof(object)), Expression.Constant(IsStrict(column)));
            }

            if (IsStrict(column))
                return ReadPresent(reader, ordinal, type);

            if (type.IsEnum)
                //A NULL reads as the default, like every other optional column. Only a table the library
                //did not create can hold one, as an enum column is declared NOT NULL.
                return Expression.Condition(
                    Expression.Call(reader, IsDBNull, ordinal),
                    Expression.Default(type),
                    ToEnum(Expression.Call(reader, GetInt32, ordinal), type));

            if (Nullable.GetUnderlyingType(type) is { IsEnum: true } enumType)
                //Read as the enum, not through GetValue: the provider hands back a boxed int, and
                //unboxing it straight to E? throws InvalidCastException.
                return Expression.Condition(
                    Expression.Call(reader, IsDBNull, ordinal),
                    Expression.Default(type),
                    Expression.Convert(ToEnum(Expression.Call(reader, GetInt32, ordinal), enumType), type));

            var boxed = Expression.Variable(typeof(object), "x" + index);
            variables.Add(boxed);
            return Expression.Block(
                Expression.Assign(boxed, Expression.Call(reader, GetValue, ordinal)),
                Expression.Condition(
                    Expression.TypeIs(boxed, typeof(DBNull)),
                    Expression.Default(type),
                    Convert(boxed, type, reader, ordinal)));
        }

        //The read of a column that holds a value, without a DBNull check: its typed getter when the
        //type has one, so that nothing is boxed.
        private static Expression ReadPresent(ParameterExpression reader, Expression ordinal, Type type)
        {
            if (TypedGetters.TryGetValue(type, out var getter))
                return Expression.Call(reader, getter, ordinal);
            if (type.IsEnum)
                return ToEnum(Expression.Call(reader, GetInt32, ordinal), type);
            return Convert(Expression.Call(reader, GetValue, ordinal), type, reader, ordinal);
        }

        /// <summary>
        ///     The read of a handler's stored type: what a required column of that type does, compiled
        ///     once per type.
        /// </summary>
        internal static class StoredValue<TStored>
        {
            internal static readonly Func<DbDataReader, int, TStored> Read = Compile();

            private static Func<DbDataReader, int, TStored> Compile()
            {
                var reader = Expression.Parameter(typeof(DbDataReader), "reader");
                var ordinal = Expression.Parameter(typeof(int), "ordinal");
                return Expression.Lambda<Func<DbDataReader, int, TStored>>(ReadPresent(reader, ordinal, typeof(TStored)), reader, ordinal).Compile();
            }
        }

        /// <summary>
        ///     The boxed value as the property type: a conversion of <see cref="DbReaderValues"/> when the
        ///     type has one, an unboxing cast otherwise. A Guid also takes the reader and the ordinal, to
        ///     read the column again when the value is bytes.
        /// </summary>
        private static Expression Convert(Expression boxed, Type type, ParameterExpression reader, Expression ordinal)
        {
            var underlying = Nullable.GetUnderlyingType(type) ?? type;
            Expression converted;
            if (underlying == Types.TypeGuid)
                converted = Expression.Call(ToGuid, boxed, reader, ordinal);
            else if (Conversions.TryGetValue(underlying, out var conversion))
                converted = Expression.Call(conversion, boxed);
            else
                return Expression.Convert(boxed, type);
            return underlying == type ? converted : Expression.Convert(converted, type);
        }

        //Through the underlying type: an enum declared over long or byte is still read from an int column.
        private static UnaryExpression ToEnum(Expression int32, Type enumType)
            => Expression.Convert(Expression.Convert(int32, Enum.GetUnderlyingType(enumType)), enumType);

        private static MethodInfo ReaderMethod(string name) => typeof(DbDataReader).GetMethod(name, [typeof(int)])!;

        private static MethodInfo ValuesMethod(string name) => typeof(DbReaderValues).GetMethod(name)!;
    }
}
