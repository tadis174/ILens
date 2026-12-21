using System.Reflection;
using System.Reflection.Emit;

namespace Tests;

/// <summary>
/// Writes builds of a library whose method returns a value of another library's enum, for the
/// tests on compare's reading of bodies in C#. Lantern.dll defines the enum Lantern.Shade, whose
/// members are Red, of value 1, and Green, of value 2. Shop.dll defines the class Shop.Picker,
/// whose static method Pick() returns the Shade of value 2, in one of two forms of IL that load the
/// same number, so that two builds differ in their IL and decompile alike while Lantern.dll lies
/// beside both. Without Lantern.dll beside a build, the decompiler writes the value as a number of
/// an unknown type. Lantern and Shop are names no other test assembly bears, so the reference
/// search finds no other Lantern.dll.
/// </summary>
internal static class LostLibraryAssembly
{
    /// <summary>
    /// Write a build of Shop.dll into a new folder below the test output, with Lantern.dll beside it
    /// where <paramref name="withLibrary"/> says so, and return its path. <paramref name="shortForm"/>
    /// writes Pick's number with ldc.i4.s, and otherwise with ldc.i4.2.
    /// </summary>
    public static string Write(bool shortForm, bool withLibrary)
    {
        var folder = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, $"LostLibrary_{Guid.NewGuid():N}")).FullName;
        var (lantern, shade) = BuildLantern();
        if (withLibrary)
            lantern.Save(Path.Combine(folder, "Lantern.dll"));

        var assembly = new PersistedAssemblyBuilder(
            new AssemblyName("Shop") { Version = new Version(1, 0, 0, 0) }, typeof(object).Assembly);
        var module = assembly.DefineDynamicModule("Shop");
        var picker = module.DefineType("Shop.Picker",
            TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.Class);
        var pick = picker.DefineMethod("Pick", MethodAttributes.Public | MethodAttributes.Static, shade, Type.EmptyTypes);
        var il = pick.GetILGenerator();
        if (shortForm)
            il.Emit(OpCodes.Ldc_I4_S, (sbyte)2);
        else
            il.Emit(OpCodes.Ldc_I4_2);
        il.Emit(OpCodes.Ret);
        picker.CreateType();

        var path = Path.Combine(folder, "Shop.dll");
        assembly.Save(path);
        return path;
    }

    private static (PersistedAssemblyBuilder Assembly, Type Shade) BuildLantern()
    {
        var assembly = new PersistedAssemblyBuilder(
            new AssemblyName("Lantern") { Version = new Version(1, 0, 0, 0) }, typeof(object).Assembly);
        var module = assembly.DefineDynamicModule("Lantern");
        var shade = module.DefineEnum("Lantern.Shade", TypeAttributes.Public, typeof(int));
        shade.DefineLiteral("Red", 1);
        shade.DefineLiteral("Green", 2);
        return (assembly, shade.CreateType());
    }

    /// <summary>
    /// Best-effort cleanup of the folders of <paramref name="paths"/>. The server keeps a file
    /// mapped while its host stays in the cache, so Delete can fail on Windows; the unique name
    /// keeps a leftover from colliding.
    /// </summary>
    public static void TryDelete(params string[] paths)
    {
        foreach (var path in paths)
        {
            try { Directory.Delete(Path.GetDirectoryName(path)!, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
