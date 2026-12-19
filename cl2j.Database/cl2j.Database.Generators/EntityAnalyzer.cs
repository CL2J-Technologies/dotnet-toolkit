using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace cl2j.Database.Generators
{
    /// <summary>
    ///     Reads an entity type the way cl2j.Database describes it at run time (<c>TableDescriptorFactory</c>):
    ///     the public readable instance properties of the type and its bases, minus <c>[Ignore]</c>, each
    ///     mapped through its <c>[Column]</c>, with the <c>Id</c> convention when no key is declared.
    ///
    ///     <para>
    ///     Anything it cannot reproduce with certainty returns <c>null</c> and the type gets no generated
    ///     reader: the reader built at run time then handles it, and reports what the run-time rules
    ///     report. Declining is always safe; guessing is not.
    ///     </para>
    /// </summary>
    internal static class EntityAnalyzer
    {
        private const string AnnotationsNamespace = "cl2j.Database.DataAnnotations";
        private const string Values = "global::cl2j.Database.Helpers.DbReaderValues";

        public static EntityModel? Analyze(INamedTypeSymbol type, CancellationToken cancellationToken)
        {
            if (!IsSupportedType(type))
                return null;

            var setsRequiredMembers = false;
            if (type.TypeKind == TypeKind.Class)
            {
                var constructor = type.InstanceConstructors.FirstOrDefault(c => c.Parameters.Length == 0);
                if (constructor is null || !IsAccessible(constructor.DeclaredAccessibility) || IsObsoleteError(constructor))
                    return null;
                setsRequiredMembers = HasAttribute(constructor, "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute");
            }

            //Type.GetProperties() also returns the public static properties the type itself declares.
            //A read cannot fill one; the run-time path says so.
            if (type.GetMembers().OfType<IPropertySymbol>().Any(p => p.IsStatic && IsColumnCandidate(p)))
                return null;

            var properties = CollectProperties(type, cancellationToken);
            if (properties is null)
                return null;

            var columns = new List<(IPropertySymbol Property, string Name, bool Key, bool Generated, bool Required, bool Json)>();
            foreach (var property in properties)
            {
                if (property.SetMethod is not { DeclaredAccessibility: Accessibility.Public } setter
                    || IsObsoleteError(property) || IsObsoleteError(setter)
                    || property.Type.TypeKind is TypeKind.Error or TypeKind.Pointer or TypeKind.FunctionPointer)
                    return null;

                var attribute = FindAttribute(property, "ColumnAttribute");
                if (attribute is not null && !IsAnnotation(attribute.AttributeClass, "ColumnAttribute"))
                    //A class derived from [Column] can set anything in its constructor.
                    return null;

                var name = NamedArgument(attribute, "Name") as string;
                var hasGenerator = NamedArgument(attribute, "KeyGenerator") is not null;
                //TableDescriptorFactory: IsKey, a source or a generator makes a key, and a key has a
                //generator when it names one.
                columns.Add((
                    property,
                    string.IsNullOrEmpty(name) ? property.Name : name!,
                    NamedArgument(attribute, "IsKey") is true || NamedArgument(attribute, "KeySource") is int and not 0 || hasGenerator,
                    hasGenerator,
                    NamedArgument(attribute, "Required") is true,
                    NamedArgument(attribute, "Json") is true));
            }

            if (columns.Select(c => c.Name).Distinct(StringComparer.Ordinal).Count() != columns.Count)
                return null;

            //DescriptorsHelpers.GetKeys: with no declared key, the column named Id is the key.
            if (columns.All(c => !c.Key))
            {
                var id = columns.FindIndex(c => c.Name == "Id");
                if (id >= 0)
                    columns[id] = columns[id] with { Key = true };
            }

            if (!setsRequiredMembers && HasUnsetRequiredMember(type, columns.Select(c => c.Property)))
                return null;

            var models = new ColumnModel[columns.Count];
            for (var i = 0; i < columns.Count; ++i)
            {
                var (property, name, _, _, _, json) = columns[i];
                models[i] = new ColumnModel(Escape(property.Name), name, ReadStatements(property.Type, i, json, IsStrict(columns[i])));
            }

            var shape = "1|" + string.Join("|", columns
                .OrderBy(c => c.Property.Name, StringComparer.Ordinal)
                .Select(c => $"{c.Property.Name}={c.Name}:{(c.Json ? 'J' : IsStrict(c) ? 'S' : 'O')}"));

            var typeName = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            return new EntityModel(typeName, typeName.Substring("global::".Length), shape, new EquatableArray<ColumnModel>(models));
        }

        //RuntimeRowReader.IsStrict: a required column, or a key without a key generator.
        private static bool IsStrict((IPropertySymbol Property, string Name, bool Key, bool Generated, bool Required, bool Json) column)
            => column.Required || (column.Key && !column.Generated);

        /// <summary>
        ///     The properties <c>Type.GetProperties()</c> would map, most derived first. <c>null</c> when
        ///     the hierarchy does something reflection and C# could resolve differently: a property hidden
        ///     with <c>new</c>, an indexer, an override that declares only one accessor.
        /// </summary>
        private static List<IPropertySymbol>? CollectProperties(INamedTypeSymbol type, CancellationToken cancellationToken)
        {
            var properties = new List<IPropertySymbol>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            var overridden = new HashSet<IPropertySymbol>(SymbolEqualityComparer.Default);

            for (var current = type; current is not null && current.SpecialType is not (SpecialType.System_Object or SpecialType.System_ValueType); current = current.BaseType)
            {
                cancellationToken.ThrowIfCancellationRequested();

                foreach (var property in current.GetMembers().OfType<IPropertySymbol>())
                {
                    if (property.IsStatic || overridden.Contains(property))
                        continue;
                    for (var o = property.OverriddenProperty; o is not null; o = o.OverriddenProperty)
                        overridden.Add(o);

                    //Every public name counts, mapped or not: a write-only property hiding a mapped one
                    //would take the assignment in C# and not in reflection.
                    if (property.DeclaredAccessibility == Accessibility.Public && !names.Add(property.Name))
                        return null;
                    if (!IsColumnCandidate(property))
                        continue;
                    if (property.IsIndexer)
                        return null;
                    if (property.IsOverride && (property.GetMethod is null || property.SetMethod is null))
                        return null;

                    properties.Add(property);
                }
            }

            return properties;
        }

        //Public, readable and not [Ignore]d: what Type.GetProperties() plus GetTableProperties() keep.
        private static bool IsColumnCandidate(IPropertySymbol property)
            => property.DeclaredAccessibility == Accessibility.Public
               && property.GetMethod is not null
               && FindAttribute(property, "IgnoreAttribute") is null;

        private static bool IsSupportedType(INamedTypeSymbol type)
        {
            if (type.TypeKind is not (TypeKind.Class or TypeKind.Struct)
                || type.IsStatic || type.IsAbstract || type.IsRefLikeType || type.IsFileLocal
                || IsObsoleteError(type))
                return false;

            for (var current = type; current is not null; current = current.ContainingType)
            {
                if (current.IsGenericType || !IsAccessible(current.DeclaredAccessibility))
                    return false;
            }
            return true;
        }

        //Reachable from a class the generator adds to the same assembly.
        private static bool IsAccessible(Accessibility accessibility)
            => accessibility is Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal;

        private static bool HasUnsetRequiredMember(INamedTypeSymbol type, IEnumerable<IPropertySymbol> assigned)
        {
            var names = new HashSet<string>(assigned.Select(p => p.Name), StringComparer.Ordinal);
            for (var current = type; current is not null; current = current.BaseType)
            {
                foreach (var member in current.GetMembers())
                {
                    var required = member switch
                    {
                        IPropertySymbol p => p.IsRequired,
                        IFieldSymbol f => f.IsRequired,
                        _ => false
                    };
                    if (required && !names.Contains(member.Name))
                        return true;
                }
            }
            return false;
        }

        /// <summary>
        ///     The statements that read column <paramref name="index"/> into <c>v{index}</c>, with the same
        ///     getters and conversions as <c>RuntimeRowReader</c> in cl2j.Database.
        /// </summary>
        private static string ReadStatements(ITypeSymbol type, int index, bool json, bool strict)
        {
            var t = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            var o = $"ordinals[{index}]";
            var v = $"v{index}";

            if (json)
                return $"var {v} = {Values}.Json<{t}>(reader, {o});";

            //A type the library does not map may have a handler on the database being read; the
            //helper casts when it has none. An enum is read as one: a handler on it changes the
            //shape, so this reader is not used then.
            var underlying = NullableOf(type);
            if (!IsBuiltIn(underlying ?? type) && (underlying ?? type).TypeKind != TypeKind.Enum)
            {
                var helper = underlying is null
                    ? $"Handled<{t}>"
                    : $"HandledNullable<{underlying.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}>";
                return $"var {v} = {Values}.{helper}(reader, {o}, handlers?[{index}], strict: {(strict ? "true" : "false")});";
            }

            if (strict)
            {
                if (TypedGetter(type) is { } getter)
                    return $"var {v} = reader.{getter}({o});";
                if (type.TypeKind == TypeKind.Enum)
                    return $"var {v} = ({t})reader.GetInt32({o});";
                return $"var {v} = {Convert($"reader.GetValue({o})", type, t, o)};";
            }

            if (type.TypeKind == TypeKind.Enum)
                return $"var {v} = reader.IsDBNull({o}) ? default({t}) : ({t})reader.GetInt32({o});";

            if (NullableOf(type) is { TypeKind: TypeKind.Enum } enumType)
            {
                var e = enumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                return $"var {v} = reader.IsDBNull({o}) ? default({t}) : ({t})({e})reader.GetInt32({o});";
            }

            var x = $"x{index}";
            return $"var {x} = reader.GetValue({o});\n            var {v} = {x} is global::System.DBNull ? default({t}) : {Convert(x, type, t, o)};";
        }

        //The types cl2j.Database maps by itself (its BuiltInTypes), read here without a handler. A type
        //mapper can still give one of them a handler: the run-time reader then serves the entity.
        private static bool IsBuiltIn(ITypeSymbol type)
            => TypedGetter(type) is not null
               || Conversion(type) is not null
               || IsSystemType(type, "TimeSpan")
               || type is IArrayTypeSymbol { Rank: 1, ElementType.SpecialType: SpecialType.System_Byte };

        //A Guid also takes the reader and the ordinal, to read the column again when the value is bytes.
        private static string Convert(string boxed, ITypeSymbol type, string typeName, string ordinal)
        {
            var underlying = NullableOf(type) ?? type;
            string call;
            if (IsSystemType(underlying, "Guid"))
                call = $"{Values}.ToGuid({boxed}, reader, {ordinal})";
            else if (Conversion(underlying) is { } conversion)
                call = $"{Values}.{conversion}({boxed})";
            else
                return $"({typeName}){boxed}";
            return SymbolEqualityComparer.Default.Equals(underlying, type) ? call : $"({typeName}){call}";
        }

        private static string? TypedGetter(ITypeSymbol type) => type.SpecialType switch
        {
            SpecialType.System_Boolean => "GetBoolean",
            SpecialType.System_Int16 => "GetInt16",
            SpecialType.System_Int32 => "GetInt32",
            SpecialType.System_Int64 => "GetInt64",
            SpecialType.System_Decimal => "GetDecimal",
            SpecialType.System_Double => "GetDouble",
            SpecialType.System_String => "GetString",
            SpecialType.System_DateTime => "GetDateTime",
            _ => IsSystemType(type, "Guid") ? "GetGuid" : null
        };

        private static string? Conversion(ITypeSymbol type) => type.SpecialType switch
        {
            SpecialType.System_Char => "ToChar",
            SpecialType.System_Byte => "ToByte",
            SpecialType.System_Single => "ToSingle",
            _ when IsSystemType(type, "DateOnly") => "ToDateOnly",
            _ when IsSystemType(type, "TimeOnly") => "ToTimeOnly",
            _ when IsSystemType(type, "DateTimeOffset") => "ToDateTimeOffset",
            SpecialType.System_DateTime => "ToDateTime",
            _ => null
        };

        private static ITypeSymbol? NullableOf(ITypeSymbol type)
            => type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
                ? nullable.TypeArguments[0]
                : null;

        private static bool IsSystemType(ITypeSymbol type, string name)
            => type.Name == name && type.ContainingType is null && type.ContainingNamespace is { Name: "System", ContainingNamespace.IsGlobalNamespace: true };

        /// <summary>
        ///     The <c>[Column]</c> or <c>[Ignore]</c> of a property, a derived attribute class included,
        ///     looking through overridden properties as <c>Attribute.GetCustomAttribute</c> does.
        /// </summary>
        private static AttributeData? FindAttribute(IPropertySymbol property, string name)
        {
            for (var current = property; current is not null; current = current.OverriddenProperty)
            {
                foreach (var attribute in current.GetAttributes())
                {
                    for (var c = attribute.AttributeClass; c is not null; c = c.BaseType)
                    {
                        if (IsAnnotation(c, name))
                            return attribute;
                    }
                }
            }
            return null;
        }

        private static bool IsAnnotation(INamedTypeSymbol? type, string name)
            => type is not null && type.Name == name && type.ContainingNamespace.ToDisplayString() == AnnotationsNamespace;

        private static object? NamedArgument(AttributeData? attribute, string name)
        {
            if (attribute is null)
                return null;
            foreach (var argument in attribute.NamedArguments)
            {
                if (argument.Key == name)
                    return argument.Value.Value;
            }
            return null;
        }

        private static bool HasAttribute(ISymbol symbol, string fullName)
            => symbol.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == fullName);

        //[Obsolete(..., true)] makes any use a compile error, which no pragma lifts.
        private static bool IsObsoleteError(ISymbol symbol)
            => symbol.GetAttributes().Any(a =>
                a.AttributeClass?.ToDisplayString() == "System.ObsoleteAttribute"
                && a.ConstructorArguments.Length == 2
                && a.ConstructorArguments[1].Value is true);

        private static string Escape(string name)
            => SyntaxFacts.IsReservedKeyword(SyntaxFacts.GetKeywordKind(name)) ? "@" + name : name;

        public static string ClassNameOf(string metadataName)
        {
            var sb = new StringBuilder("DbReader_");
            foreach (var c in metadataName)
                sb.Append(char.IsLetterOrDigit(c) ? c : '_');
            return sb.ToString();
        }
    }
}
