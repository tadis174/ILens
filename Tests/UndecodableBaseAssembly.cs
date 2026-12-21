using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace Tests;

/// <summary>
/// Writes an assembly whose class Shop.Item derives from List&lt;int[,]&gt;, a base class the
/// metadata names through a type specification. With <c>broken</c>, the array's rank in that
/// specification is set to 0 after the assembly is saved, as a tool that guards an assembly
/// against decompiling or a damaged file can leave it: the metadata reader reads it, and the
/// decompiler's type system cannot build the array. No compiler writes it.
/// </summary>
/// <remarks>
/// The assembly holds the interface Shop.IUse with Use(); Shop.Item with a constructor and a
/// virtual Use(); Shop.Sub, derived from Item and listing IUse, whose Use() overrides Item's and
/// calls Plain's; Shop.Plain, which lists IUse and declares a virtual Use(); and Shop.Caller,
/// whose Run(Plain, IUse) calls Use on both.
/// </remarks>
internal static class UndecodableBaseAssembly
{
    /// <summary>Write the assembly to a new file in the test output and return its path.</summary>
    public static string Write(bool broken)
    {
        var path = Path.Combine(AppContext.BaseDirectory, $"UndecodableBase_{Guid.NewGuid():N}.dll");
        var assembly = new PersistedAssemblyBuilder(
            new AssemblyName("UndecodableBase") { Version = new Version(1, 0, 0, 0) }, typeof(object).Assembly);
        var module = assembly.DefineDynamicModule("UndecodableBase");
        const MethodAttributes virtualMethod = MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig;

        var use = module.DefineType("Shop.IUse",
            TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
        use.DefineMethod("Use", virtualMethod | MethodAttributes.Abstract | MethodAttributes.NewSlot, typeof(void), []);
        use.CreateType();

        var plain = module.DefineType("Shop.Plain", TypeAttributes.Public | TypeAttributes.Class, typeof(object), [use]);
        var plainConstructor = plain.DefineDefaultConstructor(MethodAttributes.Public);
        var plainUse = plain.DefineMethod("Use", virtualMethod | MethodAttributes.NewSlot, typeof(void), []);
        plainUse.GetILGenerator().Emit(OpCodes.Ret);
        plain.CreateType();

        var item = module.DefineType("Shop.Item", TypeAttributes.Public | TypeAttributes.Class, typeof(List<int[,]>));
        item.DefineDefaultConstructor(MethodAttributes.Public);
        var itemUse = item.DefineMethod("Use", virtualMethod | MethodAttributes.NewSlot, typeof(void), []);
        itemUse.GetILGenerator().Emit(OpCodes.Ret);
        item.CreateType();

        var sub = module.DefineType("Shop.Sub", TypeAttributes.Public | TypeAttributes.Class, item, [use]);
        sub.DefineDefaultConstructor(MethodAttributes.Public);
        var subUse = sub.DefineMethod("Use", virtualMethod, typeof(void), []);
        var il = subUse.GetILGenerator();
        il.Emit(OpCodes.Newobj, plainConstructor);
        il.Emit(OpCodes.Callvirt, plainUse);
        il.Emit(OpCodes.Ret);
        sub.CreateType();

        var caller = module.DefineType("Shop.Caller", TypeAttributes.Public | TypeAttributes.Class);
        caller.DefineDefaultConstructor(MethodAttributes.Public);
        var run = caller.DefineMethod("Run", MethodAttributes.Public | MethodAttributes.HideBySig, typeof(void),
            [plain, use]);
        run.DefineParameter(1, ParameterAttributes.None, "plain");
        run.DefineParameter(2, ParameterAttributes.None, "use");
        il = run.GetILGenerator();
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Callvirt, plainUse);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Callvirt, use.GetMethod("Use")!);
        il.Emit(OpCodes.Ret);
        // A call that names Sub's own Use, as no C# compiler writes it for an override.
        var call = caller.DefineMethod("Call", MethodAttributes.Public | MethodAttributes.HideBySig, typeof(void), [sub]);
        call.DefineParameter(1, ParameterAttributes.None, "sub");
        il = call.GetILGenerator();
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Callvirt, subUse);
        il.Emit(OpCodes.Ret);
        caller.CreateType();

        assembly.Save(path);
        if (broken)
            SetRankToZero(path);
        return path;
    }

    /// <summary>
    /// Sets to 0 the rank of the array int[,] in the one type specification whose signature names
    /// it: 0x14 an array, 0x08 int, then the rank, 2.
    /// </summary>
    private static void SetRankToZero(string path)
    {
        var image = File.ReadAllBytes(path);
        var ranks = new List<int>();
        using (var pe = new PEReader(new MemoryStream(image)))
        {
            var metadata = pe.GetMetadataReader();
            var heap = pe.PEHeaders.MetadataStartOffset + metadata.GetHeapMetadataOffset(HeapIndex.Blob);
            for (var row = 1; row <= metadata.GetTableRowCount(TableIndex.TypeSpec); row++)
            {
                var specification = metadata.GetTypeSpecification(MetadataTokens.TypeSpecificationHandle(row));
                var start = heap + MetadataTokens.GetHeapOffset(specification.Signature);
                // A signature this short has a length of one byte.
                for (var at = start + 1; at + 2 <= start + image[start]; at++)
                {
                    if (image[at] == (byte)SignatureTypeCode.Array && image[at + 1] == (byte)SignatureTypeCode.Int32
                        && image[at + 2] == 2)
                        ranks.Add(at + 2);
                }
            }
        }
        if (ranks.Count != 1)
            throw new InvalidOperationException($"Found {ranks.Count} type specifications that name int[,], not one.");
        image[ranks[0]] = 0;
        File.WriteAllBytes(path, image);
    }

    /// <summary>Best-effort cleanup, as <see cref="BurstShapedAssembly.TryDelete"/> describes.</summary>
    public static void TryDelete(params string[] paths) => BurstShapedAssembly.TryDelete(paths);
}
