using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using cl2j.Database.CommandBuilders;
using cl2j.Database.Descriptors;

namespace cl2j.Database
{
    /// <summary>
    ///     A statement written as an interpolated string and handed to <c>Sql(...)</c> of a database or
    ///     of a session: its text, with each hole replaced by a parameter, and the values of the holes.
    ///     It runs when one of its operations is called, and can run again.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///     Each value becomes a parameter named by the convention of the command builder of the
    ///     database: <c>@p0</c>, <c>@p1</c>, ... on SQL Server, MySQL and PostgreSQL. A name the text
    ///     already uses is never generated (the names take an underscore more, <c>@p_0</c>, until none
    ///     appears in the text). <c>null</c> is sent as <see cref="DBNull"/>, declared as a value of
    ///     the static type of its hole would be. A hole is bound as a property of the same type is in
    ///     an anonymous parameter object: a value of a type the database has a type handler for, or
    ///     its type mapper gives one, is sent as what the handler stores, the handler prepares the
    ///     parameter, and the parameter is declared as the property's would be. The handler and the
    ///     type mapper are shown a column named <c>Value</c>, of the type of the hole.
    ///     </para>
    ///     <para>
    ///     Never quote a hole: <c>'{x}'</c> is refused, the value being already a parameter. For
    ///     <c>LIKE</c>, put the <c>%</c> in the value: <c>LIKE {"%" + term + "%"}</c>. See
    ///     <see cref="SqlInterpolatedStringHandler"/> for the other holes refused.
    ///     </para>
    ///     <para>
    ///     From a database, each operation opens a connection from the pool and closes it, as
    ///     <c>IDatabase.Query</c> does. From a session, it runs on the session's connection and in its
    ///     transaction, after the session's check, as the session's own raw SQL does.
    ///     </para>
    ///     <para>
    ///     The trace shows the text with its placeholders, never the values.
    ///     </para>
    /// </remarks>
    public sealed class SqlStatement
    {
        private readonly ISqlTarget target;
        private readonly string[] segments;
        private readonly object?[] values;
        private readonly Type?[] types;

        private SqlStatement(ISqlTarget target, string[] segments, object?[] values, Type?[] types)
        {
            this.target = target;
            this.segments = segments;
            this.values = values;
            this.types = types;
        }

        /// <summary>The statement <paramref name="sql"/> holds, to run on <paramref name="target"/>.</summary>
        internal static SqlStatement Of(ref SqlInterpolatedStringHandler sql, ISqlTarget target)
        {
            if (sql.Segments is not { } segments)
                throw new ArgumentException("This handler was not built from an interpolated string: pass Sql(...) an interpolated string, $\"...\".", nameof(sql));

            return new SqlStatement(target, [.. segments], [.. sql.Values], [.. sql.Types]);
        }

        /// <summary>The rows of the query.</summary>
        public Task<List<T>> Query<T>(CancellationToken cancellationToken = default)
            => target.Run(this, $"Query<{typeof(T).Name}>", async (context, rendered) =>
            {
                var watch = Stopwatch.StartNew();
                var rows = await ConnectionExtensions.ReadRows<T>(context, rendered.Text, rendered, false, cancellationToken);
                context.Trace($"Sql.Query<{typeof(T).Name}>: {rendered.Text} --> {rows.Count} rows [{watch.ElapsedMilliseconds}ms]");
                return rows;
            }, cancellationToken);

        /// <summary>The first row of the query, or the default of <typeparamref name="T"/>.</summary>
        public Task<T?> QuerySingle<T>(CancellationToken cancellationToken = default)
            => target.Run(this, $"QuerySingle<{typeof(T).Name}>", async (context, rendered) =>
            {
                var watch = Stopwatch.StartNew();
                var row = await ConnectionExtensions.ReadRow<T>(context, rendered.Text, rendered, cancellationToken);
                context.Trace($"Sql.QuerySingle<{typeof(T).Name}>: {rendered.Text} [{watch.ElapsedMilliseconds}ms]");
                return row;
            }, cancellationToken);

        /// <summary>
        ///     <see cref="Query{T}"/>, one row at a time while the reader is reading. Nothing runs until
        ///     the first row is requested. Enumerate to the end or dispose the enumerator: from a
        ///     database, the connection is held until then; from a session, the reader holds the
        ///     session's connection.
        /// </summary>
        public IAsyncEnumerable<T> QueryStream<T>(CancellationToken cancellationToken = default)
            => target.Stream(this, $"QueryStream<{typeof(T).Name}>", (context, rendered) => ConnectionExtensions.StreamRows<T>(context, rendered.Text, rendered, false, cancellationToken), cancellationToken);

        /// <summary>Runs the statement. Returns the number of rows affected, as the provider reports it.</summary>
        public Task<int> Execute(CancellationToken cancellationToken = default)
            => target.Run(this, "Execute", async (context, rendered) =>
            {
                var watch = Stopwatch.StartNew();
                var affected = await ConnectionExtensions.Execute(context, rendered.Text, rendered, cancellationToken);
                context.Trace($"Sql.Execute: {rendered.Text} --> {affected} rows affected [{watch.ElapsedMilliseconds}ms]");
                return affected;
            }, cancellationToken);

        /// <summary>
        ///     The text, each hole replaced by the placeholder of a parameter named by
        ///     <paramref name="commandBuilder"/>, and the parameters, in the order of the holes.
        /// </summary>
        internal RenderedSql Render(ICommandBuilder commandBuilder)
        {
            var formatter = commandBuilder.DatabaseFormatter;
            var prefix = NamePrefix(formatter);

            var text = new StringBuilder(segments[0]);
            var parameters = new (string Name, object? Value, ColumnDescriptor? Column)[values.Length];
            for (var i = 0; i < values.Length; ++i)
            {
                var name = prefix + i.ToString(CultureInfo.InvariantCulture);
                text.Append(formatter.FormatParameterName(name)).Append(segments[i + 1]);
                var column = ColumnOf(formatter, values[i], types[i]);
                //Converted here, before a connection is opened, so that a handler that fails costs none.
                var value = column?.TypeHandler is { } handler && values[i] is { } given ? handler.ToStoredValue(given) : values[i];
                parameters[i] = (name, value, column);
            }

            return new RenderedSql(text.ToString(), parameters);
        }

        //p, followed by as many underscores as it takes for the marker of the prefix (@p, @p_, ...)
        //to appear nowhere in the text, whatever the case: no generated name can then be a name the
        //text uses, a variable it declares included. A marker that does not carry the name, such as
        //a positional ?, names nothing the text could use.
        private string NamePrefix(IDatabaseFormatter formatter)
        {
            var prefix = "p";
            while (Collides(formatter.FormatParameterName(prefix), prefix))
                prefix += "_";
            return prefix;
        }

        private bool Collides(string marker, string prefix)
            => marker.Contains(prefix, StringComparison.Ordinal) && segments.Any(segment => segment.Contains(marker, StringComparison.OrdinalIgnoreCase));

        //A hole has no column of its own, so it is bound with the one a property of its type has in
        //an anonymous parameter object: the handler of the database, or of its type mapper, converts
        //the value and prepares the parameter, and the parameter is declared as that property's is.
        //Null for a hole of no known type, such as {null}.
        private static ColumnDescriptor? ColumnOf(IDatabaseFormatter formatter, object? value, Type? type)
            => Served(value, type) is { } served
                ? TableDescriptorFactory.Create(typeof(SqlHole<>).MakeGenericType(served), formatter).Columns[0]
                : null;

        //The type of the hole as the compiler saw it, a Nullable<T> included; the type of the value
        //where that says less (object, an interface, a base class), so that it is served by its own.
        private static Type? Served(object? value, Type? type)
        {
            if (value?.GetType() is not { } runtime)
                return type;

            return type is not null && (type == runtime || Nullable.GetUnderlyingType(type) == runtime) ? type : runtime;
        }
    }

    /// <summary>
    ///     Stands for the property of an anonymous parameter object that a hole of type
    ///     <typeparamref name="T"/> is: described by <see cref="TableDescriptorFactory"/> as such a
    ///     property is, so the column it gives a hole is the one the same type would have as a
    ///     parameter. Never instantiated.
    /// </summary>
    /// <remarks>
    ///     Marked as the compiler marks an anonymous type, which is how the conventions of the
    ///     database learn that this is a parameter object, not a table: no key convention is asked.
    /// </remarks>
    /// <typeparam name="T">The type of the hole.</typeparam>
    [CompilerGenerated]
    internal sealed class SqlHole<T>
    {
        public T Value { get; set; } = default!;
    }

    /// <summary>
    ///     A <see cref="SqlStatement"/> rendered for a command builder: its text, with placeholders,
    ///     and its parameters, named. It travels to the raw SQL operations in place of a parameter
    ///     object. Each parameter holds the value of its hole, converted by its handler if it has one,
    ///     and the column the type of the hole has as a parameter (none for a hole of no type, a null):
    ///     it is bound as the property of a parameter object of that type would be.
    /// </summary>
    internal sealed record RenderedSql(string Text, IReadOnlyList<(string Name, object? Value, ColumnDescriptor? Column)> Parameters)
    {
        /// <summary>What a failure log says of the statement: its text, never its values.</summary>
        public static string Details(RenderedSql? rendered) => rendered is null ? string.Empty : $"\n\tsql={rendered.Text}";
    }
}
