using System.Reflection;
using System.Reflection.Emit;

namespace Tests;

/// <summary>
/// Writes three assemblies for the tests on the members code calls in place of another library's
/// member, where more than one library takes part. User.dll calls and names; Near.dll defines the
/// types asked about; Far.dll defines WorkerBase, from which Near's Worker inherits Run, which
/// implements Near's IWorker.Run for Worker alone. A fourth library, Gone, is written nowhere:
/// Near's Valve implements its ITap.Close explicitly, Mid derives from its Machine and overrides
/// Turn() beside a virtual Turn(int) of its own, both of which Tip overrides, and Cup derives from
/// its Bottle and declares Shake(int). User calls IWorker.Run, ITap.Close and Mid.Turn(int), and
/// takes a Worker, a WorkerBase, a Valve, a Tip and a Cup. A fixture project cannot stand in for them, since the
/// build would need Gone to compile Near and User.
/// </summary>
internal static class RoutedCallsAssembly
{
    private const MethodAttributes Public = MethodAttributes.Public | MethodAttributes.HideBySig;
    private const MethodAttributes NewSlot = Public | MethodAttributes.Virtual | MethodAttributes.NewSlot;
    private const MethodAttributes Override = Public | MethodAttributes.Virtual;

    /// <summary>Write the three assemblies into <paramref name="folder"/>; returns User.dll's path.</summary>
    public static string Write(string folder)
    {
        var gone = AssemblyBuilder.DefineDynamicAssembly(
                new AssemblyName("Gone") { Version = new Version(1, 0, 0, 0) }, AssemblyBuilderAccess.Run)
            .DefineDynamicModule("Gone");
        var tap = Interface(gone, "Gone.ITap", "Close");
        var machine = Class(gone, "Gone.Machine");
        Method(machine, "Turn", NewSlot);
        var bottle = Class(gone, "Gone.Bottle");

        var far = Library("Far", out var farModule);
        var workerBase = Class(farModule, "Far.WorkerBase");
        Method(workerBase, "Run", NewSlot);
        workerBase.CreateType();

        var near = Library("Near", out var nearModule);
        var workerInterface = Interface(nearModule, "Near.IWorker", "Run");
        var worker = Class(nearModule, "Near.Worker", workerBase);
        worker.AddInterfaceImplementation(workerInterface);
        var valve = Class(nearModule, "Near.Valve");
        valve.AddInterfaceImplementation(tap);
        var close = Method(valve, "Gone.ITap.Close",
            MethodAttributes.Private | MethodAttributes.HideBySig | MethodAttributes.Virtual | MethodAttributes.NewSlot
                | MethodAttributes.Final);
        valve.DefineMethodOverride(close, tap.GetMethod("Close")!);
        var mid = Class(nearModule, "Near.Mid", machine.CreateType());
        Method(mid, "Turn", Override);
        var turnBy = Method(mid, "Turn", NewSlot, typeof(int));
        var tip = Class(nearModule, "Near.Tip", mid);
        Method(tip, "Turn", Override);
        Method(tip, "Turn", Override, typeof(int));
        var cup = Class(nearModule, "Near.Cup", bottle.CreateType());
        Method(cup, "Shake", Public, typeof(int));
        foreach (var type in new[] { worker, valve, mid, tip, cup })
            type.CreateType();

        var user = Library("User", out var userModule);
        var caller = Class(userModule, "User.Caller");
        var call = caller.DefineMethod("Call", Public | MethodAttributes.Static, typeof(void),
            [workerInterface, tap, mid, worker, workerBase, valve, tip, cup]);
        var il = call.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, workerInterface.GetMethod("Run")!);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Callvirt, tap.GetMethod("Close")!);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Callvirt, turnBy);
        il.Emit(OpCodes.Ret);
        caller.CreateType();

        far.Save(Path.Combine(folder, "Far.dll"));
        near.Save(Path.Combine(folder, "Near.dll"));
        string path = Path.Combine(folder, "User.dll");
        user.Save(path);
        return path;
    }

    private static PersistedAssemblyBuilder Library(string name, out ModuleBuilder module)
    {
        var assembly = new PersistedAssemblyBuilder(
            new AssemblyName(name) { Version = new Version(1, 0, 0, 0) }, typeof(object).Assembly);
        module = assembly.DefineDynamicModule(name);
        return assembly;
    }

    private static Type Interface(ModuleBuilder module, string name, string method)
    {
        var type = module.DefineType(name, TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
        type.DefineMethod(method, NewSlot | MethodAttributes.Abstract, typeof(void), Type.EmptyTypes);
        return type.CreateType();
    }

    private static TypeBuilder Class(ModuleBuilder module, string name, Type? baseType = null) =>
        module.DefineType(name, TypeAttributes.Public | TypeAttributes.Class, baseType);

    private static MethodBuilder Method(TypeBuilder type, string name, MethodAttributes attributes, params Type[] parameters)
    {
        var method = type.DefineMethod(name, attributes, typeof(void), parameters);
        method.GetILGenerator().Emit(OpCodes.Ret);
        return method;
    }
}
