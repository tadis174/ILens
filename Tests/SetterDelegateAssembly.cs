using System.Reflection;
using System.Reflection.Emit;

namespace Tests;

/// <summary>
/// Writes an assembly with a method the decompiler cannot decompile. The class
/// SetterDelegate.Shapes has the property Size, with a setter alone, and the method FromSetter,
/// which returns an Action&lt;int&gt; made from that setter: it loads the setter's address and
/// passes it to the delegate's constructor, as C++/CLI code does. C# cannot name an accessor as a
/// method, so no C# compiler writes this, and the decompiler fails with an ArgumentNullException
/// when it looks for a way to write it.
/// </summary>
internal static class SetterDelegateAssembly
{
    /// <summary>Write the assembly to a new file in the test output and return its path.</summary>
    public static string Write()
    {
        var path = Path.Combine(AppContext.BaseDirectory, $"SetterDelegate_{Guid.NewGuid():N}.dll");
        var assembly = new PersistedAssemblyBuilder(
            new AssemblyName("SetterDelegate") { Version = new Version(1, 0, 0, 0) }, typeof(object).Assembly);
        var module = assembly.DefineDynamicModule("SetterDelegate");

        var shapes = module.DefineType("SetterDelegate.Shapes", TypeAttributes.Public | TypeAttributes.Class);
        shapes.DefineDefaultConstructor(MethodAttributes.Public);
        var size = shapes.DefineProperty("Size", PropertyAttributes.None, typeof(int), null);
        var setter = shapes.DefineMethod("set_Size",
            MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.HideBySig,
            typeof(void), [typeof(int)]);
        setter.GetILGenerator().Emit(OpCodes.Ret);
        size.SetSetMethod(setter);

        var code = shapes.DefineMethod("FromSetter", MethodAttributes.Public | MethodAttributes.HideBySig,
            typeof(Action<int>), Type.EmptyTypes).GetILGenerator();
        code.Emit(OpCodes.Ldarg_0);
        code.Emit(OpCodes.Ldftn, setter);
        code.Emit(OpCodes.Newobj, typeof(Action<int>).GetConstructors()[0]);
        code.Emit(OpCodes.Ret);

        shapes.CreateType();
        assembly.Save(path);
        return path;
    }

    /// <summary>Best-effort cleanup, as <see cref="BurstShapedAssembly.TryDelete"/> describes.</summary>
    public static void TryDelete(string path) => BurstShapedAssembly.TryDelete(path);
}
