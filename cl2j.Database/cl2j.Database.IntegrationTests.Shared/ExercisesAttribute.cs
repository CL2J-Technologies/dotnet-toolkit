namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     Names a public database member that the test it marks exercises against a server, and whose
    ///     result the test reads back. <c>IntegrationMapTests</c> in <c>cl2j.Database.Tests</c> fails
    ///     when a member in scope has no such test, or when a key names no member.
    ///
    ///     <para>
    ///     The key is <c>"&lt;DeclaringType.Name&gt;.&lt;Method.Name&gt;[&lt;generic parameters&gt;](&lt;ParameterType.Name&gt;, ...)"</c>,
    ///     built from reflection names: <c>T</c> for a generic parameter, <c>IEnumerable`1</c> for a
    ///     generic type, <c>IDatabaseTable`1</c> for the generic table. A generic method lists its own
    ///     type parameters in angle brackets, because two overloads can differ only by them
    ///     (<c>Insert&lt;TIn&gt;</c> and <c>Insert&lt;TIn, TOut&gt;</c> take the same parameters).
    ///     For example
    ///     <c>"ConnectionExtensions.Query&lt;T&gt;(DbConnection, String, Object, CancellationToken, DbTransaction)"</c>.
    ///     The failure message of the map test lists missing keys ready to paste.
    ///     </para>
    /// </summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
    public sealed class ExercisesAttribute(string member) : Attribute
    {
        public string Member { get; } = member;
    }
}
