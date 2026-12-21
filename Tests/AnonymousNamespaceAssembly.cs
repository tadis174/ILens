using System.Reflection;
using System.Reflection.Emit;

namespace Tests;

/// <summary>
/// Writes an assembly in the shape a C++/CLI library has where its code declares functions in
/// anonymous namespaces: functions on the global type <c>&lt;Module&gt;</c> whose names carry the
/// code C++/CLI names such a namespace with, <c>?A0x</c> and eight hexadecimal digits, which
/// another build of the library gives another value. No C# compiler puts members on the global
/// type, so no fixture project can produce it.
/// </summary>
/// <remarks>
/// The global type holds Native.?A0x{first}.Shift(int) and Native.?A0x{first}.Scale(int), two
/// functions of one anonymous namespace; Native.?A0x{second}.Shift(int), a function of another
/// one that has the name of the first's, as a header declares it for each source file that
/// includes it; and the public Native.Compute(int), which passes its argument to the second
/// namespace's Shift and the result to Scale, or, with <c>shiftInFirst</c>, to the first
/// namespace's Shift instead. Each Shift adds 1, and Scale multiplies by 2. With <c>tag</c>, the
/// public Native.Tag() returns that text, a string literal.
/// </remarks>
internal static class AnonymousNamespaceAssembly
{
    /// <summary>Write the assembly to a new file in the test output and return its path.</summary>
    public static string Write(string first, string second, bool shiftInFirst = false, string? tag = null)
    {
        var path = Path.Combine(AppContext.BaseDirectory, $"AnonymousNamespaces_{Guid.NewGuid():N}.dll");
        var assembly = new PersistedAssemblyBuilder(
            new AssemblyName("AnonymousNamespaces") { Version = new Version(1, 0, 0, 0) }, typeof(object).Assembly);
        var module = assembly.DefineDynamicModule("AnonymousNamespaces");

        var firstShift = Function(module, $"Native.?A0x{first}.Shift", OpCodes.Add, 1);
        var scale = Function(module, $"Native.?A0x{first}.Scale", OpCodes.Mul, 2);
        var secondShift = Function(module, $"Native.?A0x{second}.Shift", OpCodes.Add, 1);

        var compute = module.DefineGlobalMethod("Native.Compute", MethodAttributes.Public | MethodAttributes.Static,
            typeof(int), [typeof(int)]);
        compute.DefineParameter(1, ParameterAttributes.None, "value");
        var il = compute.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, shiftInFirst ? firstShift : secondShift);
        il.Emit(OpCodes.Call, scale);
        il.Emit(OpCodes.Ret);

        if (tag is not null)
        {
            var tagFunction = module.DefineGlobalMethod("Native.Tag", MethodAttributes.Public | MethodAttributes.Static,
                typeof(string), []);
            il = tagFunction.GetILGenerator();
            il.Emit(OpCodes.Ldstr, tag);
            il.Emit(OpCodes.Ret);
        }

        module.CreateGlobalFunctions();
        assembly.Save(path);
        return path;
    }

    /// <summary>An internal static function on the global type that applies <paramref name="operation"/> with <paramref name="operand"/> to its argument.</summary>
    private static MethodBuilder Function(ModuleBuilder module, string name, OpCode operation, int operand)
    {
        var function = module.DefineGlobalMethod(name, MethodAttributes.Assembly | MethodAttributes.Static,
            typeof(int), [typeof(int)]);
        function.DefineParameter(1, ParameterAttributes.None, "value");
        var il = function.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldc_I4, operand);
        il.Emit(operation);
        il.Emit(OpCodes.Ret);
        return function;
    }

    /// <summary>Best-effort cleanup, as <see cref="BurstShapedAssembly.TryDelete"/> describes.</summary>
    public static void TryDelete(params string[] paths) => BurstShapedAssembly.TryDelete(paths);
}
