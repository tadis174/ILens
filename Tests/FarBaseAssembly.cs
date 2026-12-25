using System.Reflection;
using System.Reflection.Emit;

namespace Tests;

/// <summary>
/// Writes an assembly named ExternalLib whose class ExternalLib.Widget derives from Bases.Panel, a
/// class of a second assembly, Bases, that ExternalUser does not reference. It stands for a
/// version of the library other than the one ExternalUser was compiled against, whose Widget
/// derives from no class. A fixture project cannot stand in for it, since it would have to build a
/// second ExternalLib.dll.
/// </summary>
internal static class FarBaseAssembly
{
    /// <summary>
    /// Write the assembly as ExternalLib.dll into <paramref name="folder"/>, and Bases.dll, whose
    /// Panel has a method Paint, beside it where <paramref name="withBases"/> is true.
    /// </summary>
    public static void Write(string folder, bool withBases)
    {
        var bases = Named("Bases");
        var panel = bases.DefineDynamicModule("Bases")
            .DefineType("Bases.Panel", TypeAttributes.Public | TypeAttributes.Class);
        var constructor = panel.DefineDefaultConstructor(MethodAttributes.Public);
        panel.DefineMethod("Paint", MethodAttributes.Public | MethodAttributes.HideBySig, typeof(void), Type.EmptyTypes)
            .GetILGenerator().Emit(OpCodes.Ret);
        panel.CreateType();
        if (withBases)
            bases.Save(Path.Combine(folder, "Bases.dll"));

        var library = Named("ExternalLib");
        var widget = library.DefineDynamicModule("ExternalLib")
            .DefineType("ExternalLib.Widget", TypeAttributes.Public | TypeAttributes.Class, panel);
        var code = widget.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, Type.EmptyTypes)
            .GetILGenerator();
        code.Emit(OpCodes.Ldarg_0);
        code.Emit(OpCodes.Call, constructor);
        code.Emit(OpCodes.Ret);
        widget.CreateType();
        library.Save(Path.Combine(folder, "ExternalLib.dll"));
    }

    private static PersistedAssemblyBuilder Named(string name) =>
        new(new AssemblyName(name) { Version = new Version(1, 0, 0, 0) }, typeof(object).Assembly);
}
