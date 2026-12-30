using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace cl2j.Database.Helpers
{
    /// <summary>
    ///     The names a lambda gives for a list of properties: <c>x =&gt; x.Code</c> or
    ///     <c>x =&gt; new { x.Code, x.Store }</c>.
    /// </summary>
    internal static class PropertyList
    {
        internal static IReadOnlyList<string> Names<T>(Expression<Func<T, object?>> properties, [CallerArgumentExpression(nameof(properties))] string? argument = null)
        {
            var row = properties.Parameters[0];

            //A value type is boxed to be returned as object, and that is the only conversion taken.
            var body = properties.Body is UnaryExpression { NodeType: ExpressionType.Convert } boxed && boxed.Type == typeof(object)
                ? boxed.Operand
                : properties.Body;

            Expression[] members = body is NewExpression anonymous ? [.. anonymous.Arguments] : [body];
            if (members.Length == 0)
                throw Refused(argument);

            return members
                .Select(member => member is MemberExpression { Member: PropertyInfo property } access && access.Expression == row
                    ? property.Name
                    : throw Refused(argument))
                .ToList();
        }

        private static ArgumentException Refused(string? argument)
            => new("The lambda names a property of the row, or several in an anonymous object: x => x.Code, or x => new { x.Code, x.Store }.", argument);
    }
}
