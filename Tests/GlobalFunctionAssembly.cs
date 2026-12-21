using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace Tests;

/// <summary>
/// Writes an assembly in the shape a C++/CLI library has, whose global type <c>&lt;Module&gt;</c>
/// holds the functions and variables its code writes outside any class, beside what the compiler
/// and its runtime add there. No C# compiler puts members on the global type, so no fixture
/// project can produce it.
/// </summary>
/// <remarks>
/// The global type holds the variable Native.Limit and Native.Limit$initializer$, which C++/CLI
/// adds for each variable it initializes at run time; Native.Values.Compute(int), public, which
/// adds <c>addend</c> and passes the sum to Native.?A0x1f2e3d4c.Shift(int), internal, as a
/// function of an anonymous namespace is named, which adds Native.Limit; Native.Values.Make(),
/// public, which creates a Native.Gadget; and what the compiler and its runtime add: the static
/// constructor, which calls the runtime's &lt;CrtImplementationDetails&gt;.LanguageSupport.Initialize
/// and the initializer ?A0x1f2e3d4c.??__E?A0x1f2e3d4c@Limit@Native@@YMXXZ, which stores 100 into
/// Native.Limit. The public class Native.Gadget implements IDisposable and has a constructor,
/// Run(), which calls Compute with 1, and the Dispose() C++/CLI makes of a destructor: public,
/// virtual and sealed, without the new-slot flag, though System.Object declares no Dispose().
/// The classes &lt;CrtImplementationDetails&gt;.ModuleLoadException and
/// &lt;CppImplementationDetails&gt;.$ArrayType$$$BY03K stand in the namespaces C++/CLI keeps the
/// helper types of its runtime and its compiler in. Two builds whose <c>addend</c> differs differ
/// in Compute's body alone. The signatures are written in their encoded form.
/// </remarks>
internal static class GlobalFunctionAssembly
{
    /// <summary>Write the assembly to a new file in the test output and return its path.</summary>
    public static string Write(int addend = 1)
    {
        var path = Path.Combine(AppContext.BaseDirectory, $"GlobalFunctions_{Guid.NewGuid():N}.dll");
        var metadata = new MetadataBuilder();
        metadata.AddModule(0, metadata.GetOrAddString("GlobalFunctions.dll"), metadata.GetOrAddGuid(Guid.NewGuid()),
            default, default);
        metadata.AddAssembly(metadata.GetOrAddString("GlobalFunctions"), new Version(1, 0, 0, 0), default, default, 0,
            AssemblyHashAlgorithm.None);

        var core = typeof(object).Assembly.GetName();
        var coreReference = metadata.AddAssemblyReference(metadata.GetOrAddString(core.Name!), core.Version!, default,
            metadata.GetOrAddBlob(core.GetPublicKeyToken()!), default, default);
        var objectType = metadata.AddTypeReference(coreReference,
            metadata.GetOrAddString("System"), metadata.GetOrAddString("Object"));
        var disposable = metadata.AddTypeReference(coreReference,
            metadata.GetOrAddString("System"), metadata.GetOrAddString("IDisposable"));
        // 0x20 an instance method, no parameters, returning void (0x01).
        var objectConstructor = metadata.AddMemberReference(objectType, metadata.GetOrAddString(".ctor"),
            metadata.GetOrAddBlob(new byte[] { 0x20, 0x00, 0x01 }));

        // The fields' and methods' rows, in the order they are added below.
        var limit = MetadataTokens.FieldDefinitionHandle(1);
        var compute = MetadataTokens.MethodDefinitionHandle(2);
        var shift = MetadataTokens.MethodDefinitionHandle(3);
        var initialize = MetadataTokens.MethodDefinitionHandle(4);
        var initializer = MetadataTokens.MethodDefinitionHandle(5);
        var gadgetConstructor = MetadataTokens.MethodDefinitionHandle(7);

        // 0x06 a field, 0x08 int.
        var intField = metadata.GetOrAddBlob(new byte[] { 0x06, 0x08 });
        metadata.AddFieldDefinition(FieldAttributes.Public | FieldAttributes.Static,
            metadata.GetOrAddString("Native.Limit"), intField);
        metadata.AddFieldDefinition(FieldAttributes.Assembly | FieldAttributes.Static,
            metadata.GetOrAddString("Native.Limit$initializer$"), intField);

        var code = new BlobBuilder();
        var bodies = new MethodBodyStreamEncoder(code);
        // 0x00 a static method, then the count of parameters, the return type and each
        // parameter's type: 0x01 void, 0x08 int, 0x12 0x08 the class of the type definition row 2.
        byte[] staticVoid = [0x00, 0x00, 0x01];
        byte[] staticIntOfInt = [0x00, 0x01, 0x08, 0x08];

        Method(".cctor", MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.SpecialName
            | MethodAttributes.RTSpecialName, staticVoid, MetadataTokens.ParameterHandle(1), il =>
        {
            il.Call(initialize);
            il.Call(initializer);
        });
        Method("Native.Values.Compute", MethodAttributes.Public | MethodAttributes.Static, staticIntOfInt,
            metadata.AddParameter(ParameterAttributes.None, metadata.GetOrAddString("value"), 1), il =>
        {
            il.LoadArgument(0);
            il.LoadConstantI4(addend);
            il.OpCode(ILOpCode.Add);
            il.Call(shift);
        });
        Method("Native.?A0x1f2e3d4c.Shift", MethodAttributes.Assembly | MethodAttributes.Static, staticIntOfInt,
            metadata.AddParameter(ParameterAttributes.None, metadata.GetOrAddString("value"), 1), il =>
        {
            il.LoadArgument(0);
            il.OpCode(ILOpCode.Ldsfld);
            il.Token(limit);
            il.OpCode(ILOpCode.Add);
        });
        var none = MetadataTokens.ParameterHandle(3);
        Method("<CrtImplementationDetails>.LanguageSupport.Initialize", MethodAttributes.Assembly | MethodAttributes.Static,
            staticVoid, none, _ => { });
        Method("?A0x1f2e3d4c.??__E?A0x1f2e3d4c@Limit@Native@@YMXXZ", MethodAttributes.Assembly | MethodAttributes.Static,
            staticVoid, none, il =>
        {
            il.LoadConstantI4(100);
            il.OpCode(ILOpCode.Stsfld);
            il.Token(limit);
        });
        Method("Native.Values.Make", MethodAttributes.Public | MethodAttributes.Static, [0x00, 0x00, 0x12, 0x08], none, il =>
        {
            il.OpCode(ILOpCode.Newobj);
            il.Token(gadgetConstructor);
        });
        // 0x20 an instance method.
        Method(".ctor", MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName
            | MethodAttributes.RTSpecialName, [0x20, 0x00, 0x01], none, il =>
        {
            il.LoadArgument(0);
            il.Call(objectConstructor);
        });
        Method("Run", MethodAttributes.Public | MethodAttributes.HideBySig, [0x20, 0x00, 0x08], none, il =>
        {
            il.LoadConstantI4(1);
            il.Call(compute);
        });
        Method("Dispose", MethodAttributes.Public | MethodAttributes.Final | MethodAttributes.Virtual
            | MethodAttributes.HideBySig, [0x20, 0x00, 0x01], none, _ => { });

        // The global type, which every module's type table starts with, holds both fields and the
        // first six methods; the class holds the last three; the helper types hold nothing.
        var noFields = MetadataTokens.FieldDefinitionHandle(3);
        var noMethods = MetadataTokens.MethodDefinitionHandle(10);
        metadata.AddTypeDefinition(default, default, metadata.GetOrAddString("<Module>"), default,
            MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
        var gadget = metadata.AddTypeDefinition(TypeAttributes.Public | TypeAttributes.Class,
            metadata.GetOrAddString("Native"), metadata.GetOrAddString("Gadget"), objectType,
            noFields, gadgetConstructor);
        metadata.AddInterfaceImplementation(gadget, disposable);
        metadata.AddTypeDefinition(TypeAttributes.NotPublic | TypeAttributes.Class,
            metadata.GetOrAddString("<CrtImplementationDetails>"), metadata.GetOrAddString("ModuleLoadException"),
            objectType, noFields, noMethods);
        metadata.AddTypeDefinition(TypeAttributes.NotPublic | TypeAttributes.Sealed | TypeAttributes.Class,
            metadata.GetOrAddString("<CppImplementationDetails>"), metadata.GetOrAddString("$ArrayType$$$BY03K"),
            objectType, noFields, noMethods);

        var image = new BlobBuilder();
        new ManagedPEBuilder(PEHeaderBuilder.CreateLibraryHeader(), new MetadataRootBuilder(metadata), code)
            .Serialize(image);
        using (var file = File.Create(path))
            image.WriteContentTo(file);
        return path;

        // A method whose body is what emit writes, then ret.
        void Method(string name, MethodAttributes attributes, byte[] signature, ParameterHandle parameters,
            Action<InstructionEncoder> emit)
        {
            var il = new InstructionEncoder(new BlobBuilder());
            emit(il);
            il.OpCode(ILOpCode.Ret);
            metadata.AddMethodDefinition(attributes, MethodImplAttributes.IL, metadata.GetOrAddString(name),
                metadata.GetOrAddBlob(signature), bodies.AddMethodBody(il, maxStack: 3), parameters);
        }
    }

    /// <summary>Best-effort cleanup, as <see cref="BurstShapedAssembly.TryDelete"/> describes.</summary>
    public static void TryDelete(params string[] paths) => BurstShapedAssembly.TryDelete(paths);
}
