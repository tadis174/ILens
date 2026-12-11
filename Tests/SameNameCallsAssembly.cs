using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace Tests;

/// <summary>
/// Writes an assembly whose code calls by-reference methods of classes whose libraries are
/// missing, in shapes a compiler writes only with extern aliases or after a tool renamed a
/// library. Calls.User.Both(ref int) passes its parameter to Fill of the class Shared.Box in
/// LibA and to Take of a class of the same name in LibB. Calls.User.Twice(ref int) passes it to
/// Fill through LibA and through LibB, so that a match of rows by the method's name would lend
/// Both's call of Fill the library of Twice's second. Calls.User.TakeTwice(ref int) passes it to
/// Take through LibB and through LibC. Calls.User.Add(ref int) passes it to
/// System.Runtime.CompilerServices.Unsafe.Add&lt;int&gt;(ref int, int) through a library named
/// Missing, or through System.Runtime.CompilerServices.Unsafe 6.0.0.0, the package's, where the
/// caller asks for it. LibB, LibC, Missing and the package are never written. The core library the
/// assembly names is netstandard, without a public key token, so that a folder can hold an empty
/// one beside it (<see cref="EmptyCoreAssembly"/>): then no library defines Unsafe, and the
/// decompiler adds a stand-in for it. The decompiler takes an assembly without a target framework
/// attribute and without a strong-named reference to a core library for one built for the .NET
/// Framework.
/// </summary>
internal static class SameNameCallsAssembly
{
    private static readonly Version LibraryVersion = new(1, 0, 0, 0);

    /// <summary>
    /// Write Calls.dll into <paramref name="folder"/> and return its path. Add calls Unsafe through
    /// the package's library where <paramref name="unsafeFromItsPackage"/> is true.
    /// </summary>
    public static string Write(string folder, bool unsafeFromItsPackage = false)
    {
        var metadata = new MetadataBuilder();
        metadata.AddModule(0, metadata.GetOrAddString("Calls.dll"), metadata.GetOrAddGuid(Guid.NewGuid()),
            default, default);
        metadata.AddAssembly(metadata.GetOrAddString("Calls"), LibraryVersion, default, default, 0,
            AssemblyHashAlgorithm.None);

        var objectType = metadata.AddTypeReference(Library("netstandard", new Version(2, 0, 0, 0)),
            metadata.GetOrAddString("System"), metadata.GetOrAddString("Object"));
        var boxOfA = Box(Library("LibA", LibraryVersion));
        var boxOfB = Box(Library("LibB", LibraryVersion));
        var boxOfC = Box(Library("LibC", LibraryVersion));
        var unsafeLibrary = unsafeFromItsPackage
            ? Library("System.Runtime.CompilerServices.Unsafe", new Version(6, 0, 0, 0))
            : Library("Missing", LibraryVersion);
        var unsafeClass = metadata.AddTypeReference(unsafeLibrary,
            metadata.GetOrAddString("System.Runtime.CompilerServices"), metadata.GetOrAddString("Unsafe"));

        // The signatures in their encoded form: 0x00 a static method, 0x10 a generic one followed
        // by its count of type parameters, then the count of parameters, the return type and each
        // parameter's type, where 0x01 is void, 0x08 int, 0x10 a reference to the type after it,
        // and 0x1E 0x00 the method's first type parameter. 0x0A 0x01 0x08 instantiates it with int.
        var fill = metadata.AddMemberReference(boxOfA, metadata.GetOrAddString("Fill"),
            metadata.GetOrAddBlob(new byte[] { 0x00, 0x01, 0x01, 0x10, 0x08 }));
        var fillOfB = metadata.AddMemberReference(boxOfB, metadata.GetOrAddString("Fill"),
            metadata.GetOrAddBlob(new byte[] { 0x00, 0x01, 0x01, 0x10, 0x08 }));
        var take = metadata.AddMemberReference(boxOfB, metadata.GetOrAddString("Take"),
            metadata.GetOrAddBlob(new byte[] { 0x00, 0x01, 0x08, 0x10, 0x08 }));
        var takeOfC = metadata.AddMemberReference(boxOfC, metadata.GetOrAddString("Take"),
            metadata.GetOrAddBlob(new byte[] { 0x00, 0x01, 0x08, 0x10, 0x08 }));
        var add = metadata.AddMethodSpecification(
            metadata.AddMemberReference(unsafeClass, metadata.GetOrAddString("Add"),
                metadata.GetOrAddBlob(new byte[] { 0x10, 0x01, 0x02, 0x10, 0x1E, 0x00, 0x10, 0x1E, 0x00, 0x08 })),
            metadata.GetOrAddBlob(new byte[] { 0x0A, 0x01, 0x08 }));

        var code = new BlobBuilder();
        var bodies = new MethodBodyStreamEncoder(code);
        // Both returns what Take returns; Add drops the reference Unsafe.Add returns.
        Method("Both", [0x00, 0x01, 0x08, 0x10, 0x08], il =>
        {
            il.LoadArgument(0);
            il.Call(fill);
            il.LoadArgument(0);
            il.Call(take);
        });
        Method("Add", [0x00, 0x01, 0x01, 0x10, 0x08], il =>
        {
            il.LoadArgument(0);
            il.LoadConstantI4(1);
            il.Call(add);
            il.OpCode(ILOpCode.Pop);
        });
        Method("Twice", [0x00, 0x01, 0x01, 0x10, 0x08], il =>
        {
            il.LoadArgument(0);
            il.Call(fill);
            il.LoadArgument(0);
            il.Call(fillOfB);
        });
        // TakeTwice drops what each Take returns.
        Method("TakeTwice", [0x00, 0x01, 0x01, 0x10, 0x08], il =>
        {
            il.LoadArgument(0);
            il.Call(take);
            il.OpCode(ILOpCode.Pop);
            il.LoadArgument(0);
            il.Call(takeOfC);
            il.OpCode(ILOpCode.Pop);
        });

        // The row every module's type table starts with, then the class, which holds the methods.
        metadata.AddTypeDefinition(default, default, metadata.GetOrAddString("<Module>"), default,
            MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
        metadata.AddTypeDefinition(
            TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.Class,
            metadata.GetOrAddString("Calls"), metadata.GetOrAddString("User"), objectType,
            MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));

        var path = Path.Combine(folder, "Calls.dll");
        var image = new BlobBuilder();
        new ManagedPEBuilder(PEHeaderBuilder.CreateLibraryHeader(), new MetadataRootBuilder(metadata), code)
            .Serialize(image);
        using (var file = File.Create(path))
            image.WriteContentTo(file);
        return path;

        AssemblyReferenceHandle Library(string name, Version version) =>
            metadata.AddAssemblyReference(metadata.GetOrAddString(name), version, default, default, default, default);

        TypeReferenceHandle Box(AssemblyReferenceHandle library) =>
            metadata.AddTypeReference(library, metadata.GetOrAddString("Shared"), metadata.GetOrAddString("Box"));

        // A public static method without parameter rows, whose body is what emit writes, then ret.
        void Method(string name, byte[] signature, Action<InstructionEncoder> emit)
        {
            var il = new InstructionEncoder(new BlobBuilder());
            emit(il);
            il.OpCode(ILOpCode.Ret);
            metadata.AddMethodDefinition(MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
                MethodImplAttributes.IL, metadata.GetOrAddString(name), metadata.GetOrAddBlob(signature),
                bodies.AddMethodBody(il, maxStack: 2), MetadataTokens.ParameterHandle(1));
        }
    }

    /// <summary>
    /// Write LibA.dll into <paramref name="folder"/>, with the class Shared.Box. It declares
    /// Fill(out int) where <paramref name="withFill"/> is true, and nothing where it is false, as
    /// a library of another version does.
    /// </summary>
    public static void WriteLibA(string folder, bool withFill)
    {
        var assembly = new PersistedAssemblyBuilder(
            new AssemblyName("LibA") { Version = LibraryVersion }, typeof(object).Assembly);
        var box = assembly.DefineDynamicModule("LibA").DefineType("Shared.Box",
            TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.Class);
        if (withFill)
        {
            var fill = box.DefineMethod("Fill", MethodAttributes.Public | MethodAttributes.Static, typeof(void),
                [typeof(int).MakeByRefType()]);
            fill.DefineParameter(1, ParameterAttributes.Out, "value");
            var il = fill.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Stind_I4);
            il.Emit(OpCodes.Ret);
        }
        box.CreateType();
        assembly.Save(Path.Combine(folder, "LibA.dll"));
    }
}
