using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;

namespace cl2j.Database.Tests.PublicApi
{
    /// <summary>
    ///     Writes the public API of an assembly as text, one line per type and member, sorted
    ///     ordinally so that the result is the same from one run, and one platform, to the next.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Listed: the public types (nested public types included) and, in each, the members a
    ///         caller can reach: public and protected (protected internal included, since outside
    ///         the assembly it is protected). Left out: internal and private members, explicit
    ///         interface implementations (private), members marked <c>[CompilerGenerated]</c> (what
    ///         a record synthesises), the members of a delegate, which the runtime provides, and
    ///         internal interfaces in a base list.
    ///     </para>
    ///     <para>
    ///         Each line starts with its kind (<c>type</c>, <c>ctor</c>, <c>method</c>,
    ///         <c>property</c>, <c>field</c>, <c>event</c>, <c>enum-value</c>), then its modifiers,
    ///         then a C#-like signature: the full name of the declaring type, generic parameters and
    ///         their constraints, parameter names and passing modes, default values, and nullable
    ///         reference annotations. Base types and interfaces are written without their nullable
    ///         annotations, and value tuples as <c>System.ValueTuple&lt;...&gt;</c>, without element
    ///         names.
    ///     </para>
    ///     <para>
    ///         The nullable annotations are read from the metadata the compiler writes
    ///         (<c>NullableAttribute</c> and <c>NullableContextAttribute</c>), not through
    ///         <see cref="NullabilityInfoContext" />: that one reports what a type parameter may hold,
    ///         so an unconstrained <c>T</c> written without <c>?</c> came out as <c>T?</c> in some
    ///         signatures and not in others. The list records what was written.
    ///     </para>
    /// </remarks>
    internal static class PublicApiFormatter
    {
        private const BindingFlags Declared = BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        private const string NullableAttribute = "System.Runtime.CompilerServices.NullableAttribute";
        private const string NullableContextAttribute = "System.Runtime.CompilerServices.NullableContextAttribute";
        private const byte Annotated = 2;

        private static readonly Dictionary<Type, string> Keywords = new()
        {
            [typeof(bool)] = "bool",
            [typeof(byte)] = "byte",
            [typeof(sbyte)] = "sbyte",
            [typeof(char)] = "char",
            [typeof(decimal)] = "decimal",
            [typeof(double)] = "double",
            [typeof(float)] = "float",
            [typeof(int)] = "int",
            [typeof(uint)] = "uint",
            [typeof(nint)] = "nint",
            [typeof(nuint)] = "nuint",
            [typeof(long)] = "long",
            [typeof(ulong)] = "ulong",
            [typeof(short)] = "short",
            [typeof(ushort)] = "ushort",
            [typeof(object)] = "object",
            [typeof(string)] = "string",
            [typeof(void)] = "void",
        };

        /// <summary>The public API of <paramref name="assembly" />, one line per entry, sorted ordinally.</summary>
        public static IReadOnlyList<string> Format(Assembly assembly)
            => [.. assembly.GetExportedTypes()
                .Where(t => !IsCompilerGenerated(t))
                .SelectMany(Lines)
                .Order(StringComparer.Ordinal)];

        /// <summary>
        ///     The lines of one type, whatever its own accessibility (which its <c>type</c> line
        ///     states): <see cref="Format" /> only passes public ones, the tests pass private fixtures.
        /// </summary>
        public static IReadOnlyList<string> FormatType(Type type) => [.. Lines(type).Order(StringComparer.Ordinal)];

        private static IEnumerable<string> Lines(Type type)
        {
            yield return TypeLine(type);

            if (IsDelegate(type))
                yield break;

            var name = TypeName(type);
            if (type.IsEnum)
            {
                foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Static))
                    yield return $"enum-value {name}.{field.Name} = {Convert.ToString(field.GetRawConstantValue(), CultureInfo.InvariantCulture)}";
                yield break;
            }

            var properties = type.GetProperties(Declared);
            var events = type.GetEvents(Declared);
            var accessors = properties.SelectMany(p => p.GetAccessors(true))
                .Concat(events.SelectMany(e => new[] { e.AddMethod, e.RemoveMethod, e.RaiseMethod }))
                .OfType<MethodInfo>()
                .ToHashSet();

            foreach (var constructor in type.GetConstructors(Declared).Where(c => !c.IsStatic && IsVisible(c) && !IsCompilerGenerated(c)))
                yield return $"ctor {Access(constructor)} {name}({Parameters(constructor)})";

            foreach (var method in type.GetMethods(Declared).Where(m => IsVisible(m) && !accessors.Contains(m) && !IsCompilerGenerated(m)))
                yield return MethodLine(method, name);

            foreach (var property in properties.Where(p => p.GetAccessors(true).Any(IsVisible) && !IsCompilerGenerated(p)))
                yield return PropertyLine(property, name);

            foreach (var field in type.GetFields(Declared).Where(f => IsVisible(f) && !f.IsSpecialName && !IsCompilerGenerated(f)))
                yield return FieldLine(field, name);

            foreach (var @event in events.Where(e => e.AddMethod is { } add && IsVisible(add) && !IsCompilerGenerated(e)))
            {
                var flags = Flags.Of(@event.CustomAttributes, @event.DeclaringType);
                yield return $"event {Join(Access(@event.AddMethod!), MethodModifiers(@event.AddMethod!))} {TypeName(@event.EventHandlerType!, flags)} {name}.{@event.Name}";
            }
        }

        private static string TypeLine(Type type)
        {
            var name = TypeName(type);
            if (IsDelegate(type))
            {
                var invoke = type.GetMethod("Invoke")!;
                return $"type {TypeAccess(type)} delegate {ReturnType(invoke)} {name}({Parameters(invoke)}){Constraints(type.GetGenericArguments())}";
            }

            string kind;
            var modifiers = new List<string>();
            var bases = new List<string>();
            if (type.IsInterface)
            {
                kind = "interface";
            }
            else if (type.IsEnum)
            {
                kind = "enum";
                bases.Add(TypeName(Enum.GetUnderlyingType(type)));
            }
            else if (type.IsValueType)
            {
                kind = IsRecordStruct(type) ? "record struct" : "struct";
                if (HasAttribute(type.CustomAttributes, "System.Runtime.CompilerServices.IsReadOnlyAttribute"))
                    modifiers.Add("readonly");
                if (type.IsByRefLike)
                    modifiers.Add("ref");
            }
            else
            {
                kind = type.GetMethod("<Clone>$", Declared) is not null ? "record" : "class";
                if (type.IsAbstract && type.IsSealed)
                    modifiers.Add("static");
                else if (type.IsAbstract)
                    modifiers.Add("abstract");
                else if (type.IsSealed)
                    modifiers.Add("sealed");
                if (type.BaseType is { } baseType && baseType != typeof(object))
                    bases.Add(TypeName(baseType));
            }

            // An internal interface is an implementation detail: a caller cannot name it. The
            // interface itself is checked, not its type arguments, which are the type's business.
            if (!type.IsEnum)
            {
                bases.AddRange(type.GetInterfaces()
                    .Where(i => (i.IsGenericType ? i.GetGenericTypeDefinition() : i).IsVisible)
                    .Select(i => TypeName(i))
                    .Order(StringComparer.Ordinal));
            }

            var baseList = bases.Count == 0 ? "" : " : " + string.Join(", ", bases);
            return $"type {Join(TypeAccess(type), string.Join(' ', modifiers))} {kind} {name}{baseList}{Constraints(type.GetGenericArguments())}";
        }

        private static string MethodLine(MethodInfo method, string typeName)
        {
            var generics = method.IsGenericMethodDefinition ? $"<{string.Join(", ", method.GetGenericArguments().Select(a => a.Name))}>" : "";
            var constraints = method.IsGenericMethodDefinition ? Constraints(method.GetGenericArguments()) : "";
            return $"method {Join(Access(method), MethodModifiers(method))} {ReturnType(method)} {typeName}.{method.Name}{generics}({Parameters(method)}){constraints}";
        }

        private static string PropertyLine(PropertyInfo property, string typeName)
        {
            var getter = property.GetMethod is { } g && IsVisible(g) ? g : null;
            var setter = property.SetMethod is { } s && IsVisible(s) ? s : null;
            var main = getter is not null && (setter is null || getter.IsPublic || !setter.IsPublic) ? getter : setter!;
            var access = Access(main);

            var accessorList = new List<string>();
            if (getter is not null)
                accessorList.Add(Join(Access(getter) == access ? "" : Access(getter), "get;"));
            if (setter is not null)
            {
                var init = setter.ReturnParameter.GetRequiredCustomModifiers().Any(m => m.FullName == "System.Runtime.CompilerServices.IsExternalInit");
                accessorList.Add(Join(Access(setter) == access ? "" : Access(setter), init ? "init;" : "set;"));
            }

            var required = HasAttribute(property.CustomAttributes, "System.Runtime.CompilerServices.RequiredMemberAttribute") ? "required" : "";
            var indexParameters = property.GetIndexParameters();
            var member = indexParameters.Length == 0
                ? property.Name
                : $"this[{string.Join(", ", indexParameters.Select(p => Parameter(p, false)))}]";
            var type = TypeName(property.PropertyType, Flags.Of(property.CustomAttributes, property.DeclaringType));
            return $"property {Join(access, MethodModifiers(main), required)} {type} {typeName}.{member} {{ {string.Join(' ', accessorList)} }}";
        }

        private static string FieldLine(FieldInfo field, string typeName)
        {
            var modifiers = field.IsLiteral ? "const" : Join(field.IsStatic ? "static" : "", field.IsInitOnly ? "readonly" : "");
            var required = HasAttribute(field.CustomAttributes, "System.Runtime.CompilerServices.RequiredMemberAttribute") ? "required" : "";
            var value = field.IsLiteral ? " = " + Literal(field.GetRawConstantValue(), field.FieldType) : "";
            var type = TypeName(field.FieldType, Flags.Of(field.CustomAttributes, field.DeclaringType));
            return $"field {Join(field.IsPublic ? "public" : "protected", modifiers, required)} {type} {typeName}.{field.Name}{value}";
        }

        private static string MethodModifiers(MethodInfo method)
        {
            var modifiers = new List<string>();
            if (method.IsStatic)
                modifiers.Add("static");

            if (method.DeclaringType!.IsInterface)
            {
                // An instance member of an interface is abstract or virtual by definition; only a
                // static one says which.
                if (method.IsStatic && method.IsAbstract)
                    modifiers.Add("abstract");
                else if (method.IsStatic && method.IsVirtual)
                    modifiers.Add("virtual");
                return string.Join(' ', modifiers);
            }

            // An override reuses the slot of the method it overrides; a virtual method, and the
            // implementation of an interface member, takes a new one.
            var isOverride = method.IsVirtual && (method.Attributes & MethodAttributes.NewSlot) == 0;
            if (isOverride)
                modifiers.Add(method.IsAbstract ? "abstract override" : method.IsFinal ? "sealed override" : "override");
            else if (method.IsAbstract)
                modifiers.Add("abstract");
            else if (method.IsVirtual && !method.IsFinal)
                modifiers.Add("virtual");
            return string.Join(' ', modifiers);
        }

        private static string ReturnType(MethodInfo method)
        {
            var returnParameter = method.ReturnParameter;
            var flags = Flags.Of(returnParameter.CustomAttributes, method);
            if (!method.ReturnType.IsByRef)
                return TypeName(method.ReturnType, flags);
            var prefix = HasAttribute(returnParameter.CustomAttributes, "System.Runtime.CompilerServices.IsReadOnlyAttribute") ? "ref readonly " : "ref ";
            return prefix + TypeName(method.ReturnType.GetElementType()!, flags);
        }

        private static string Parameters(MethodBase method)
        {
            var isExtension = method.IsDefined(typeof(ExtensionAttribute), false);
            return string.Join(", ", method.GetParameters().Select(p => Parameter(p, isExtension && p.Position == 0)));
        }

        private static string Parameter(ParameterInfo parameter, bool isThis)
        {
            var type = parameter.ParameterType;
            var attributes = parameter.CustomAttributes;
            var modifiers = new List<string>();
            if (isThis)
                modifiers.Add("this");
            if (type.IsByRef)
            {
                type = type.GetElementType()!;
                if (HasAttribute(attributes, "System.Runtime.CompilerServices.RequiresLocationAttribute"))
                    modifiers.Add("ref readonly");
                else if (HasAttribute(attributes, "System.Runtime.CompilerServices.IsReadOnlyAttribute"))
                    modifiers.Add("in");
                else if (parameter.IsOut)
                    modifiers.Add("out");
                else
                    modifiers.Add("ref");
            }
            if (parameter.IsDefined(typeof(ParamArrayAttribute), false) || HasAttribute(attributes, "System.Runtime.CompilerServices.ParamCollectionAttribute"))
                modifiers.Add("params");

            var text = Join(string.Join(' ', modifiers), TypeName(type, Flags.Of(attributes, parameter.Member)), parameter.Name ?? "");
            return parameter.HasDefaultValue ? $"{text} = {Literal(parameter.DefaultValue, type)}" : text;
        }

        private static string Literal(object? value, Type type)
        {
            var underlying = Nullable.GetUnderlyingType(type) ?? type;
            if (value is null)
                return type.IsValueType && Nullable.GetUnderlyingType(type) is null ? "default" : "null";
            if (underlying.IsEnum)
            {
                var name = Enum.GetName(underlying, value);
                return name is null
                    ? $"({TypeName(underlying)}){Convert.ToString(Convert.ChangeType(value, Enum.GetUnderlyingType(underlying), CultureInfo.InvariantCulture), CultureInfo.InvariantCulture)}"
                    : $"{TypeName(underlying)}.{name}";
            }

            return value switch
            {
                string s => Quote(s, '"'),
                char c => Quote(c.ToString(), '\''),
                bool b => b ? "true" : "false",
                double d => d.ToString("R", CultureInfo.InvariantCulture),
                float f => f.ToString("R", CultureInfo.InvariantCulture),
                _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "",
            };
        }

        private static string Quote(string text, char quote)
        {
            var builder = new StringBuilder().Append(quote);
            foreach (var c in text)
            {
                builder.Append(c switch
                {
                    '\\' => "\\\\",
                    '\n' => "\\n",
                    '\r' => "\\r",
                    '\t' => "\\t",
                    '\0' => "\\0",
                    _ when c == quote => "\\" + c,
                    _ => c.ToString(),
                });
            }
            return builder.Append(quote).ToString();
        }

        private static string Constraints(Type[] genericArguments)
        {
            var builder = new StringBuilder();
            foreach (var parameter in genericArguments.Where(a => a.IsGenericParameter))
            {
                var attributes = parameter.GenericParameterAttributes;
                var isStruct = attributes.HasFlag(GenericParameterAttributes.NotNullableValueTypeConstraint);
                var types = parameter.GetGenericParameterConstraints()
                    .Where(t => !(isStruct && t == typeof(ValueType)))
                    .Select(t => TypeName(t))
                    .ToList();

                // The flag on a type parameter itself: 1 for a not-null constraint, 2 for a nullable one.
                var flag = Flags.Of(parameter.CustomAttributes, (MemberInfo?)parameter.DeclaringMethod ?? parameter.DeclaringType).Next();
                var parts = new List<string>();
                if (attributes.HasFlag(GenericParameterAttributes.ReferenceTypeConstraint))
                    parts.Add(flag == Annotated ? "class?" : "class");
                else if (isStruct)
                    parts.Add(HasAttribute(parameter.CustomAttributes, "System.Runtime.CompilerServices.IsUnmanagedAttribute") ? "unmanaged" : "struct");
                else if (types.Count == 0 && flag == 1)
                    parts.Add("notnull");
                parts.AddRange(types);
                if (attributes.HasFlag(GenericParameterAttributes.DefaultConstructorConstraint) && !isStruct)
                    parts.Add("new()");
                if (attributes.HasFlag(GenericParameterAttributes.AllowByRefLike))
                    parts.Add("allows ref struct");

                if (parts.Count > 0)
                    builder.Append(" where ").Append(parameter.Name).Append(" : ").Append(string.Join(", ", parts));
            }
            return builder.ToString();
        }

        /// <summary>
        ///     The C#-like full name of a type: namespace, declaring types, generic arguments, and the
        ///     nullable annotations of <paramref name="flags" /> when given. The flags are consumed in
        ///     the order the compiler wrote them: one per reference type, array and type parameter, then
        ///     its type arguments or element type; one for a generic value type; none for a non-generic
        ///     value type; a nullable value type is its underlying type followed by <c>?</c>.
        /// </summary>
        private static string TypeName(Type type, Flags? flags = null)
        {
            if (type.IsByRef)
                return TypeName(type.GetElementType()!, flags);
            if (type.IsPointer)
                return TypeName(type.GetElementType()!) + "*";
            if (Nullable.GetUnderlyingType(type) is { } underlying)
                return TypeName(underlying, flags) + "?";
            if (type.IsArray)
            {
                var arrayFlag = flags?.Next();
                return TypeName(type.GetElementType()!, flags) + "[" + new string(',', type.GetArrayRank() - 1) + "]" + Mark(arrayFlag);
            }
            if (type.IsGenericParameter)
            {
                var isStruct = type.GenericParameterAttributes.HasFlag(GenericParameterAttributes.NotNullableValueTypeConstraint);
                return type.Name + (isStruct ? "" : Mark(flags?.Next()));
            }

            var isGeneric = type.IsGenericType;
            byte? flag = type.IsValueType && !isGeneric ? null : flags?.Next();
            if (Keywords.TryGetValue(type, out var keyword))
                return keyword + Mark(flag);

            var arguments = type.GetGenericArguments();
            var chain = new List<Type>();
            for (var current = type; current is not null; current = current.DeclaringType)
                chain.Insert(0, current);

            var builder = new StringBuilder();
            if (!string.IsNullOrEmpty(type.Namespace))
                builder.Append(type.Namespace).Append('.');
            var used = 0;
            foreach (var level in chain)
            {
                if (level != chain[0])
                    builder.Append('.');
                var name = level.Name;
                var tick = name.IndexOf('`', StringComparison.Ordinal);
                var arity = tick < 0 ? 0 : int.Parse(name[(tick + 1)..], CultureInfo.InvariantCulture);
                builder.Append(tick < 0 ? name : name[..tick]);
                if (arity > 0)
                {
                    var names = new List<string>();
                    for (var i = used; i < used + arity; i++)
                        names.Add(TypeName(arguments[i], flags));
                    builder.Append('<').Append(string.Join(", ", names)).Append('>');
                    used += arity;
                }
            }
            return builder.Append(type.IsValueType ? "" : Mark(flag)).ToString();
        }

        private static string Mark(byte? flag) => flag == Annotated ? "?" : "";

        private static string TypeAccess(Type type)
        {
            if (type.IsPublic || type.IsNestedPublic)
                return "public";
            if (type.IsNestedFamily)
                return "protected";
            if (type.IsNestedFamORAssem)
                return "protected internal";
            if (type.IsNestedFamANDAssem)
                return "private protected";
            return type.IsNestedPrivate ? "private" : "internal";
        }

        private static string Access(MethodBase method) => method.IsPublic ? "public" : "protected";

        private static bool IsVisible(MethodBase method) => method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly;

        private static bool IsVisible(FieldInfo field) => field.IsPublic || field.IsFamily || field.IsFamilyOrAssembly;

        private static bool IsDelegate(Type type) => type.BaseType == typeof(MulticastDelegate);

        private static bool IsRecordStruct(Type type)
            => type.GetMethod("PrintMembers", Declared) is { } printMembers && IsCompilerGenerated(printMembers);

        private static bool IsCompilerGenerated(MemberInfo member) => member.IsDefined(typeof(CompilerGeneratedAttribute), false);

        private static bool HasAttribute(IEnumerable<CustomAttributeData> attributes, string attributeName)
            => attributes.Any(a => a.AttributeType.FullName == attributeName);

        private static string Join(params string[] parts) => string.Join(' ', parts.Where(p => p.Length > 0));

        /// <summary>
        ///     The nullable flags of one signature element (0 oblivious, 1 not annotated, 2 annotated),
        ///     in the order the compiler wrote them. They come from its own <c>NullableAttribute</c>
        ///     (one byte for every position, or one per position), else from the nearest enclosing
        ///     <c>NullableContextAttribute</c> (method, then type, then outer types), else 0.
        /// </summary>
        private sealed class Flags
        {
            private readonly byte[] values;
            private int next;

            private Flags(byte[] values) => this.values = values;

            public static Flags Of(IEnumerable<CustomAttributeData> attributes, MemberInfo? scope)
            {
                if (Read(attributes, NullableAttribute) is { } own)
                    return new Flags(own);
                for (; scope is not null; scope = scope.DeclaringType)
                {
                    if (Read(scope.CustomAttributes, NullableContextAttribute) is { } context)
                        return new Flags(context);
                }
                return new Flags([0]);
            }

            public byte Next() => values.Length == 1 ? values[0] : next < values.Length ? values[next++] : (byte)0;

            private static byte[]? Read(IEnumerable<CustomAttributeData> attributes, string attributeName)
            {
                var attribute = attributes.FirstOrDefault(a => a.AttributeType.FullName == attributeName);
                return attribute?.ConstructorArguments[0].Value switch
                {
                    byte b => [b],
                    IReadOnlyCollection<CustomAttributeTypedArgument> bytes => [.. bytes.Select(b => (byte)b.Value!)],
                    _ => null,
                };
            }
        }
    }
}
