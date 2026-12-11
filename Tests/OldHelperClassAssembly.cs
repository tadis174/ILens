using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;

namespace Tests;

/// <summary>
/// Writes an assembly with the helper class an older C# compiler wrote, which Roslyn no longer
/// writes, so no fixture project can produce it: <see cref="HelperClass"/> holds a field named
/// <c>$$method0x6000001-1</c>, as the native compiler named the table of a switch on strings, one
/// named <c>__StaticArrayInit0</c>, one named Payload whose type is the top-level struct
/// <c>__StaticArrayInitTypeSize=8</c>, and one named Kept, which no rule of the decompiler hides.
/// </summary>
internal static class OldHelperClassAssembly
{
    public const string HelperClass = "<PrivateImplementationDetails>{2F6A3C1E-0D4B-4E8A-9C7F-1B2D3E4F5A6B}";

    /// <summary>Write the assembly to a new file in the test output and return its path.</summary>
    public static string Write()
    {
        var path = Path.Combine(AppContext.BaseDirectory, $"OldHelperClass_{Guid.NewGuid():N}.dll");
        var assembly = new PersistedAssemblyBuilder(
            new AssemblyName("OldHelperClass") { Version = new Version(1, 0, 0, 0) }, typeof(object).Assembly);
        var module = assembly.DefineDynamicModule("OldHelperClass");

        var size8 = module.DefineType("__StaticArrayInitTypeSize=8",
            TypeAttributes.NotPublic | TypeAttributes.Sealed | TypeAttributes.ExplicitLayout,
            typeof(ValueType), PackingSize.Size1, 8);
        var helper = module.DefineType(HelperClass, TypeAttributes.NotPublic | TypeAttributes.Class | TypeAttributes.Sealed);
        helper.SetCustomAttribute(new CustomAttributeBuilder(
            typeof(CompilerGeneratedAttribute).GetConstructor(Type.EmptyTypes)!, []));
        helper.DefineField("$$method0x6000001-1", typeof(Dictionary<string, int>), FieldAttributes.Assembly | FieldAttributes.Static);
        helper.DefineField("__StaticArrayInit0", typeof(int), FieldAttributes.Assembly | FieldAttributes.Static);
        helper.DefineField("Payload", size8, FieldAttributes.Assembly | FieldAttributes.Static);
        helper.DefineField("Kept", typeof(int), FieldAttributes.Assembly | FieldAttributes.Static);

        size8.CreateType();
        helper.CreateType();
        assembly.Save(path);
        return path;
    }
}
