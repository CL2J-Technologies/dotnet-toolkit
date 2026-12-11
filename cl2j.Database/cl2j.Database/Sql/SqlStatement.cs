using System.Diagnostics;
using System.Globalization;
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
    ///     appears in the text). <c>null</c> is sent as <see cref="DBNull"/>. A value of a type the
    ///     database has a type handler for is sent as what the handler stores.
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

        private SqlStatement(ISqlTarget target, string[] segments, object?[] values)
        {
            this.target = target;
            this.segments = segments;
            this.values = values;
        }

        /// <summary>The statement <paramref name="sql"/> holds, to run on <paramref name="target"/>.</summary>
        internal static SqlStatement Of(ref SqlInterpolatedStringHandler sql, ISqlTarget target)
        {
            if (sql.Segments is not { } segments)
                throw new ArgumentException("This handler was not built from an interpolated string: pass Sql(...) an interpolated string, $\"...\".", nameof(sql));

            return new SqlStatement(target, [.. segments], [.. sql.Values]);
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
            var parameters = new (string Name, object? Value)[values.Length];
            for (var i = 0; i < values.Length; ++i)
            {
                var name = prefix + i.ToString(CultureInfo.InvariantCulture);
                text.Append(formatter.FormatParameterName(name)).Append(segments[i + 1]);
                parameters[i] = (name, Stored(formatter, values[i]));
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

        //As a property of the type would be: a value whose type has a handler is sent as what it stores.
        private static object? Stored(IDatabaseFormatter formatter, object? value)
            => value is not null && formatter.TypeHandlers?.Find(value.GetType()) is { } handler ? handler.ToStoredValue(value) : value;
    }

    /// <summary>
    ///     A <see cref="SqlStatement"/> rendered for a command builder: its text, with placeholders,
    ///     and its parameters, named. It travels to the raw SQL operations in place of a parameter
    ///     object, and its parameters are bound as they are.
    /// </summary>
    internal sealed record RenderedSql(string Text, IReadOnlyList<(string Name, object? Value)> Parameters)
    {
        /// <summary>What a failure log says of the statement: its text, never its values.</summary>
        public static string Details(RenderedSql? rendered) => rendered is null ? string.Empty : $"\n\tsql={rendered.Text}";
    }
}
