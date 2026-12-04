using System.Reflection;
using System.Reflection.Emit;
using cl2j.Database.DataAnnotations;

namespace cl2j.Database.Tests
{
    /// <summary>
    ///     A type with one property for each of the columns, whatever they are named, for names that
    ///     are only known when the test runs.
    /// </summary>
    internal static class NamedColumn
    {
        private static readonly ModuleBuilder Module = AssemblyBuilder
            .DefineDynamicAssembly(new AssemblyName("cl2j.Database.Tests.Named"), AssemblyBuilderAccess.Run)
            .DefineDynamicModule("Named");

        private static int count;

        public static Type Type(params string[] columns)
        {
            var type = Module.DefineType($"Named{Interlocked.Increment(ref count)}", TypeAttributes.Public);
            for (var i = 0; i < columns.Length; ++i)
                Define(type, $"Value{i}", columns[i]);

            return type.CreateType();
        }

        private static void Define(TypeBuilder type, string name, string column)
        {
            var field = type.DefineField("_" + name, typeof(int), FieldAttributes.Private);
            var property = type.DefineProperty(name, PropertyAttributes.None, typeof(int), null);
            const MethodAttributes accessor = MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.HideBySig;

            var get = type.DefineMethod("get_" + name, accessor, typeof(int), System.Type.EmptyTypes);
            var il = get.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, field);
            il.Emit(OpCodes.Ret);

            var set = type.DefineMethod("set_" + name, accessor, null, [typeof(int)]);
            il = set.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Stfld, field);
            il.Emit(OpCodes.Ret);

            property.SetGetMethod(get);
            property.SetSetMethod(set);
            property.SetCustomAttribute(new CustomAttributeBuilder(
                typeof(ColumnAttribute).GetConstructor(System.Type.EmptyTypes)!, [],
                [typeof(ColumnAttribute).GetProperty(nameof(ColumnAttribute.Name))!], [column]));
        }
    }
}
