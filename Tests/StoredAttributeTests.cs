using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Tests;

/// <summary>
/// End-to-end tests for <c>analyze</c> about an attribute the compiler writes no attribute row
/// for: one it keeps as flags or in table rows of their own, in the assembly's row, as a type
/// forward or as declarative security. The StoredAttributes fixture carries one of each. It
/// defines StructLayoutAttribute itself, as the framework's core library does, and names the
/// classes of the others nowhere but in what the compiler stores.
/// </summary>
public sealed class StoredAttributeTests : IClassFixture<ILensServerFixture>
{
    private const string Interop = "System.Runtime.InteropServices.";
    private const string Layout = Interop + "StructLayoutAttribute";
    private const string Import = Interop + "DllImportAttribute";
    private const string Marshal = Interop + "MarshalAsAttribute";
    private const string MethodImpl = "System.Runtime.CompilerServices.MethodImplAttribute";
    private const string Version = "System.Reflection.AssemblyVersionAttribute";
    private const string Security = "System.Security.Permissions.SecurityPermissionAttribute";
    private const string Role = "StoredAttributes.RolePermissionAttribute";
    private const string OnAssembly = "assembly StoredAttributes";
    private const string Native = "StoredAttributes.Native.";
    private const string NotReferenced = "This assembly neither defines nor references a type of that name.";

    private readonly ILensServerFixture _server;

    public StoredAttributeTests(ILensServerFixture server) => _server = server;

    // A type, the kind asked about it, and the whole answer.
    public static TheoryData<string, string, string> OnTypes => new()
    {
        { Version, "applied_to", $"1 symbol marked with {Version}:\n{OnAssembly}" },
        { Version, "used_by", $"1 user of {Version}:\n{OnAssembly}" },
        {
            "System.Reflection.AssemblyFlagsAttribute", "applied_to",
            $"1 symbol marked with System.Reflection.AssemblyFlagsAttribute:\n{OnAssembly}"
        },
        {
            "System.Reflection.AssemblyAlgorithmIdAttribute", "applied_to",
            $"1 symbol marked with System.Reflection.AssemblyAlgorithmIdAttribute:\n{OnAssembly}"
        },
        // The fixture sets no culture.
        {
            "System.Reflection.AssemblyCultureAttribute", "applied_to",
            "No symbols marked with System.Reflection.AssemblyCultureAttribute"
        },
        {
            "System.Runtime.CompilerServices.TypeForwardedToAttribute", "applied_to",
            $"1 symbol marked with System.Runtime.CompilerServices.TypeForwardedToAttribute:\n{OnAssembly}"
        },
        // Plain has the layout it would have without its attribute and Empty the one the compiler
        // gives an empty struct, so neither is listed.
        {
            Layout, "applied_to",
            $"4 symbols marked with {Layout}:\nStoredAttributes.EmptySized\nStoredAttributes.OneByte\n" +
            "StoredAttributes.Packed\nStoredAttributes.Sized"
        },
        {
            Layout, "used_by",
            $"4 users of {Layout}:\nStoredAttributes.EmptySized\nStoredAttributes.OneByte\n" +
            "StoredAttributes.Packed\nStoredAttributes.Sized"
        },
        // Not Imported's constructor, whose flags the compiler sets.
        {
            MethodImpl, "applied_to",
            $"3 symbols marked with {MethodImpl}:\nStoredAttributes.Imported.Call()\n{Native}Apart()\n{Native}Inside()"
        },
        // On a field, a return value and a parameter.
        {
            Marshal, "applied_to",
            $"4 symbols marked with {Marshal}:\n{Native}Buffer\n{Native}Give()\n{Native}Items\n{Native}Take(string)"
        },
        { Import, "used_by", $"2 users of {Import}:\n{Native}WithError()\n{Native}WithoutError()" },
        // Without the namespace, although no row of the assembly names the class.
        { "DllImportAttribute", "applied_to", $"2 symbols marked with {Import}:\n{Native}WithError()\n{Native}WithoutError()" },
        {
            Interop + "DefaultParameterValueAttribute", "applied_to",
            $"1 symbol marked with {Interop}DefaultParameterValueAttribute:\n{Native}Default(ref int)"
        },
        // Not ReadOnly, whose in and ref readonly parameters carry the attribute's flag without it.
        { Interop + "InAttribute", "applied_to", $"1 symbol marked with {Interop}InAttribute:\n{Native}Read(ref int)" },
        {
            "System.Runtime.CompilerServices.SpecialNameAttribute", "applied_to",
            $"2 symbols marked with System.Runtime.CompilerServices.SpecialNameAttribute:\n{Native}Changed\n{Native}Special()"
        },
        // The assembly's own attribute shares its row with the one the compiler writes.
        {
            Security, "applied_to",
            $"3 symbols marked with {Security}:\nStoredAttributes.Guarded\nStoredAttributes.Guarded.Run()\n{OnAssembly}"
        },
        {
            Security, "used_by",
            $"3 users of {Security}:\nStoredAttributes.Guarded\nStoredAttributes.Guarded.Run()\n{OnAssembly}"
        },
        // Nothing carries it, which the flags show, so no line casts doubt on the name.
        { "System.SerializableAttribute", "applied_to", "No symbols marked with System.SerializableAttribute" },
        { "System.SerializableAttribute", "used_by", "No users of System.SerializableAttribute" },
        // An enum such an attribute takes, which no row of the assembly names.
        { Interop + "UnmanagedType", "used_by", $"4 users of {Interop}UnmanagedType:\n{Native}Buffer\n{Native}Give()\n{Native}Items\n{Native}Take(string)" },
        { "UnmanagedType", "used_by", $"4 users of {Interop}UnmanagedType:\n{Native}Buffer\n{Native}Give()\n{Native}Items\n{Native}Take(string)" },
        { Interop + "VarEnum", "used_by", $"1 user of {Interop}VarEnum:\n{Native}Items" },
        // Not WithoutError, whose attribute sets neither.
        { Interop + "CallingConvention", "used_by", $"1 user of {Interop}CallingConvention:\n{Native}WithError()" },
        { Interop + "CharSet", "used_by", $"2 users of {Interop}CharSet:\n{Native}WithError()\n{Layout}.CharSet" },
        // Neither Plain nor Empty, as for the attribute.
        {
            Interop + "LayoutKind", "used_by",
            $"6 users of {Interop}LayoutKind:\nStoredAttributes.EmptySized\nStoredAttributes.OneByte\n" +
            "StoredAttributes.Packed\nStoredAttributes.Sized\n" +
            $"{Layout}..ctor(LayoutKind)\n{Layout}.Make()"
        },
        {
            "System.Runtime.CompilerServices.MethodImplOptions", "used_by",
            "3 users of System.Runtime.CompilerServices.MethodImplOptions:\n" +
            $"StoredAttributes.Imported.Call()\n{Native}Apart()\n{Native}Inside()"
        },
        {
            "System.Runtime.CompilerServices.MethodCodeType", "used_by",
            $"1 user of System.Runtime.CompilerServices.MethodCodeType:\n{Native}Inside()"
        },
        { "System.Reflection.AssemblyNameFlags", "used_by", $"1 user of System.Reflection.AssemblyNameFlags:\n{OnAssembly}" },
        {
            "System.Configuration.Assemblies.AssemblyHashAlgorithm", "used_by",
            $"1 user of System.Configuration.Assemblies.AssemblyHashAlgorithm:\n{OnAssembly}"
        },
        // Every security attribute takes the action; one of them sets a value of another enum.
        {
            "System.Security.Permissions.SecurityAction", "used_by",
            "5 users of System.Security.Permissions.SecurityAction:\nStoredAttributes.Guarded\n" +
            $"StoredAttributes.Guarded.Run()\nStoredAttributes.Restricted\n{Role}..ctor(SecurityAction)\n{OnAssembly}"
        },
        {
            "System.Security.Permissions.SecurityPermissionFlag", "used_by",
            "1 user of System.Security.Permissions.SecurityPermissionFlag:\nStoredAttributes.Guarded.Run()"
        },
        // The control: a name that is no such attribute's keeps the line.
        {
            "Nowhere.SerializableAttribute", "applied_to",
            $"No symbols marked with Nowhere.SerializableAttribute\n{NotReferenced}"
        },
    };

    [Theory]
    [MemberData(nameof(OnTypes))]
    public async Task Analyze_OnAnAttributeStoredWithoutARow_ListsWhatCarriesIt(string typeName, string kind, string expected) =>
        Assert.Equal(expected, await Analyze(_server.Client, FixturePath, typeName, kind));

    // A type, one of its members, the kind asked about it, and the whole answer.
    public static TheoryData<string, string, string, string> OnMembers => new()
    {
        // Of a class the assembly defines, beside the code that sets the field.
        {
            Layout, "Pack", "assigned_by",
            $"2 writers of {Layout}.Pack [declared]:\nStoredAttributes.Packed\n{Layout}.Make()"
        },
        { Import, "SetLastError", "assigned_by", $"1 writer of {Import}.SetLastError:\n{Native}WithError()" },
        { Marshal, "SizeConst", "assigned_by", $"1 writer of {Marshal}.SizeConst:\n{Native}Buffer" },
        // A field no attribute sets, told apart by those one does.
        {
            Import, "EntryPoint", "assigned_by",
            $"No writers of {Import}.EntryPoint\n" +
            $"This assembly references no member EntryPoint of {Import}. It references: CallingConvention, CharSet, SetLastError."
        },
        {
            Layout, ".ctor", "used_by",
            $"1 user of {Layout}..ctor(LayoutKind) [declared]:\n{Layout}.Make()\n{NoConstructor(Layout)}"
        },
        {
            Import, ".ctor", "used_by",
            $"No users of {Import}..ctor\nThis assembly references no member .ctor of {Import}. " +
            $"It references: CallingConvention, CharSet, SetLastError.\n{NoConstructor(Import)}"
        },
        {
            Layout, ".ctor", "call_sites",
            $"1 call to {Layout}..ctor(LayoutKind):\n{Layout}.Make()\n" +
            $"  new StructLayoutAttribute(LayoutKind.Auto) {{ Pack = 4 }}\n{NoConstructor(Layout)}"
        },
        // Nothing carries the attribute, so nothing is left unchecked.
        {
            "System.SerializableAttribute", ".ctor", "used_by",
            "No users of System.SerializableAttribute..ctor\n" +
            "This assembly references no member of System.SerializableAttribute."
        },
        {
            Security, "SkipVerification", "assigned_by",
            $"No writers of {Security}.SkipVerification\n" +
            $"This assembly references no member SkipVerification of {Security}. It references: .ctor.\n" +
            NotReadSecurity($"{Security} sets", "SkipVerification", "it")
        },
        // A security attribute whose class the assembly defines sets one of its fields.
        {
            Role, "Role", "assigned_by",
            $"No writers of {Role}.Role [declared]\n{NotReadSecurity($"{Role} sets", "Role", "it")}"
        },
        // Asked through the class that declares the property, which both security attributes inherit.
        {
            "System.Security.Permissions.SecurityAttribute", "Unrestricted", "assigned_by",
            "No writers of System.Security.Permissions.SecurityAttribute.Unrestricted\n" +
            $"{NotReferenced}\n" +
            NotReadSecurity($"{Role}, {Security} set", "Unrestricted", "them")
        },
        // Nothing carries the attribute, so the calls to System.Object's member, which the class
        // inherits, are none of its uses.
        {
            "System.SerializableAttribute", "ToString", "used_by",
            "No users of System.SerializableAttribute.ToString\n" +
            "This assembly references no member of System.SerializableAttribute."
        },
        // Attributes were given values of the enum, but no row names it, so no code calls its members.
        {
            Interop + "UnmanagedType", "ToString", "used_by",
            $"No users of {Interop}UnmanagedType.ToString\n" +
            $"This assembly references no member of {Interop}UnmanagedType."
        },
        {
            "System.SerializableAttribute", "ToString", "call_sites",
            "No calls to System.SerializableAttribute.ToString\n" +
            "This assembly references no member of System.SerializableAttribute."
        },
    };

    [Theory]
    [MemberData(nameof(OnMembers))]
    public async Task Analyze_OnAMemberOfAnAttributeStoredWithoutARow_CountsWhatIsStored(
        string typeName, string memberName, string kind, string expected) =>
        Assert.Equal(expected, await Analyze(_server.Client, FixturePath, typeName, kind, memberName));

    [Fact]
    public Task Analyze_AppliedTo_OnTheVersionTheCompilerWritesWithoutTheAttribute_NamesNoAssembly() =>
        WithServerOver(
            root => ForwardingAssembly.Write(root, "Unversioned", new Version(0, 0, 0, 0)),
            async (client, path) =>
                Assert.Equal($"No symbols marked with {Version}", await Analyze(client, path, Version, "applied_to")));

    // InterfaceShapes allows unsafe code and writes no security attribute, so its one is the compiler's.
    [Theory]
    [InlineData(Security, "applied_to", null, "No symbols marked with " + Security)]
    [InlineData(Security, "used_by", null, "No users of " + Security)]
    [InlineData("System.Security.Permissions.SecurityAction", "used_by", null, "No users of System.Security.Permissions.SecurityAction")]
    [InlineData(Security, "assigned_by", "SkipVerification",
        "No writers of " + Security + ".SkipVerification\n" +
        "This assembly references no member SkipVerification of " + Security + ". It references: .ctor.")]
    public async Task Analyze_OnTheSecurityAttributeOfAnAssemblyThatAllowsUnsafeCode_DoesNotCountIt(
        string typeName, string kind, string? memberName, string expected) =>
        Assert.Equal(expected, await Analyze(_server.Client,
            UnsafePath, typeName, kind, memberName));

    // ModernUser writes the attribute in the form the compiler adds as well, so its row holds two.
    [Theory]
    [InlineData(Security, "applied_to", "1 symbol marked with " + Security + ":\nassembly ModernUser")]
    [InlineData("System.Security.Permissions.SecurityAction", "used_by",
        "1 user of System.Security.Permissions.SecurityAction:\nassembly ModernUser")]
    public async Task Analyze_OnASecurityAttributeWrittenAsTheCompilerWritesIt_CountsTheSecond(
        string typeName, string kind, string expected) =>
        Assert.Equal(expected, await Analyze(_server.Client,
            Path.Combine(AppContext.BaseDirectory, "ModernUser.dll"), typeName, kind));

    [Fact]
    public Task Analyze_OnTheSecurityAttributeOfAnAssemblyWhoseModuleAllowsNoUnsafeCode_ListsTheAssembly() =>
        // The mark's class under another name: nothing then made the compiler write the attribute.
        WithServerOver(
            root => Damaged(root, "UnverifiableCodeAttribute"u8.ToArray(), "UnverifiableCodeAttributX"u8.ToArray(), times: 1, UnsafePath),
            async (client, path) => Assert.Equal(
                $"1 symbol marked with {Security}:\nassembly InterfaceShapes",
                await Analyze(client, path, Security, "applied_to")));

    [Fact]
    public Task Analyze_UsedBy_OnTheActionOfASecurityRowWhoseSecondAttributeCannotBeRead_ListsTheAssembly() =>
        // The row begins with a period, the count of its attributes and the length of the first's name.
        WithServerOver(
            root => Damaged(root, [0x2E, 0x01, 0x80, 0x8B, .. "System.Sec"u8], [0x2E, 0x02, 0x80, 0x8B, .. "System.Sec"u8], times: 1, UnsafePath),
            async (client, path) => Assert.Equal(
                "1 user of System.Security.Permissions.SecurityAction:\nassembly InterfaceShapes",
                await Analyze(client, path, "System.Security.Permissions.SecurityAction", "used_by")));

    [Fact]
    public Task Analyze_AppliedTo_OnTheLayoutOfAnEmptyStructWhoseSizeCannotBeRead_NamesTheStruct() =>
        WithServerOver(WithAnEmptyStructOfUnreadableSize, async (client, path) => Assert.Equal(
            $"4 symbols marked with {Layout}:\nStoredAttributes.EmptySized\nStoredAttributes.OneByte\n" +
            "StoredAttributes.Packed\nStoredAttributes.Sized\n" +
            $"Not checked: whether StoredAttributes.Empty carries {Layout}; an attribute on it cannot be decoded",
            await Analyze(client, path, Layout, "applied_to")));

    // What the compiler stores shows that no attribute takes a value of the enum, so no line casts
    // doubt on the name.
    [Theory]
    [InlineData(Interop + "UnmanagedType")]
    [InlineData("System.Reflection.AssemblyNameFlags")]
    [InlineData("System.Security.Permissions.SecurityAction")]
    public Task Analyze_UsedBy_OnAnEnumNoStoredAttributeWasGiven_FindsNoUser(string typeName) =>
        WithServerOver(
            root => ForwardingAssembly.Write(root, "Unversioned", new Version(0, 0, 0, 0)),
            async (client, path) =>
                Assert.Equal($"No users of {typeName}", await Analyze(client, path, typeName, "used_by")));

    [Fact]
    public Task Analyze_AppliedTo_OnASecurityAttributeOutsideAnyNamespace_ListsWhatCarriesIt()
    {
        // The fixture with the class's name written without a namespace, at the same length, where
        // the security rows hold it: no other row of the assembly names such a class.
        const string bare = "SystemXSecurityXPermissionsXSecurityPermissionAttribute";
        return WithServerOver(
            root => Damaged(root, Encoding.ASCII.GetBytes(Security), Encoding.ASCII.GetBytes(bare), times: 4),
            async (client, path) => Assert.Equal(
                $"3 symbols marked with {bare}:\nStoredAttributes.Guarded\nStoredAttributes.Guarded.Run()\n{OnAssembly}",
                await Analyze(client, path, bare, "applied_to")));
    }

    [Theory]
    [InlineData(null, "applied_to", "1 symbol marked with " + Import + ":\n" + Native + "WithError()\n")]
    [InlineData(null, "used_by", "1 user of " + Import + ":\n" + Native + "WithError()\n")]
    [InlineData("SetLastError", "assigned_by", "1 writer of " + Import + ".SetLastError:\n" + Native + "WithError()\n")]
    public Task Analyze_OnAnAttributeStoredWithoutARow_NamesAMemberWhoseAttributesCannotBeDecoded(
        string? memberName, string kind, string expected) =>
        // WithoutError's other attribute is Mark<int>. Its row, a generic class (0x15 0x12) with
        // its token, a count of one type argument and int (0x08), gets a count of two.
        WithServerOver(
            root => Damaged(root, [0x05, 0x15, 0x12, MarkToken(), 0x01, 0x08], [0x05, 0x15, 0x12, MarkToken(), 0x02, 0x08], times: 1),
            async (client, path) => Assert.Equal(
                expected + $"Not checked: whether {Native}WithoutError() carries {Import}; an attribute on it cannot be decoded",
                await Analyze(client, path, Import, kind, memberName)));

    [Fact]
    public Task Analyze_UsedBy_OnAnEnumAStoredAttributeTakes_NamesAMemberWhoseAttributesCannotBeDecoded() =>
        WithServerOver(
            root => Damaged(root, [0x05, 0x15, 0x12, MarkToken(), 0x01, 0x08], [0x05, 0x15, 0x12, MarkToken(), 0x02, 0x08], times: 1),
            async (client, path) => Assert.Equal(
                $"1 user of {Interop}CallingConvention:\n{Native}WithError()\n" +
                $"Not checked: whether {Native}WithoutError() names {Interop}CallingConvention; an attribute on it cannot be decoded",
                await Analyze(client, path, Interop + "CallingConvention", "used_by")));

    [Fact]
    public Task Analyze_UsedBy_OnAnAssemblyWithASecurityRowThatCannotBeRead_AnswersFromTheRest() =>
        WithServerOver(WithASecurityRowOutsideTheBlobs, async (client, path) =>
            Assert.Equal($"1 user of System.Action:\n{Native}Changed", await Analyze(client, path, "System.Action", "used_by")));

    /// <summary>
    /// Write the fixture into <paramref name="root"/> with the bytes of its first declarative
    /// security row placed past the end of the blobs, and return its path.
    /// </summary>
    private static string WithASecurityRowOutsideTheBlobs(string root)
    {
        var bytes = File.ReadAllBytes(FixturePath);
        using var file = new PEReader(new MemoryStream(bytes));
        var metadata = file.GetMetadataReader();
        Assert.True(metadata.GetHeapSize(HeapIndex.Blob) < 0xFFFF);
        // The row ends with the place of its bytes among the blobs.
        var end = file.PEHeaders.MetadataStartOffset + metadata.GetTableMetadataOffset(TableIndex.DeclSecurity)
            + metadata.GetTableRowSize(TableIndex.DeclSecurity);
        bytes[end - 2] = bytes[end - 1] = 0xFF;
        var path = Path.Combine(root, "StoredAttributes.dll");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>
    /// Write the fixture into <paramref name="root"/> with a size of the struct Empty no layout can
    /// have, and return its path.
    /// </summary>
    private static string WithAnEmptyStructOfUnreadableSize(string root)
    {
        var bytes = File.ReadAllBytes(FixturePath);
        using var file = new PEReader(new MemoryStream(bytes));
        var metadata = file.GetMetadataReader();
        var empty = metadata.TypeDefinitions.Single(handle =>
            metadata.GetString(metadata.GetTypeDefinition(handle).Name) == "Empty");
        // A row holds the packing in two bytes, the size in four and the type's row number in two.
        var start = file.PEHeaders.MetadataStartOffset + metadata.GetTableMetadataOffset(TableIndex.ClassLayout);
        var length = metadata.GetTableRowSize(TableIndex.ClassLayout);
        Assert.Equal(8, length);
        var row = Enumerable.Range(0, metadata.GetTableRowCount(TableIndex.ClassLayout))
            .Select(index => start + index * length)
            .Single(at => BitConverter.ToUInt16(bytes, at + 6) == MetadataTokens.GetRowNumber(empty));
        bytes[row + 5] = 0x80;
        var path = Path.Combine(root, "StoredAttributes.dll");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>The byte a signature of the fixture names the class MarkAttribute&lt;T&gt; with.</summary>
    private static byte MarkToken()
    {
        using var file = new PEReader(File.OpenRead(FixturePath));
        var metadata = file.GetMetadataReader();
        var mark = metadata.TypeDefinitions.Single(handle =>
            metadata.GetString(metadata.GetTypeDefinition(handle).Name) == "MarkAttribute`1");
        return checked((byte)CodedIndex.TypeDefOrRefOrSpec(mark));
    }

    /// <summary>
    /// Write the fixture, or the assembly <paramref name="source"/>, into <paramref name="root"/>
    /// with <paramref name="written"/> in place of <paramref name="found"/>, which it holds
    /// <paramref name="times"/> times, and return its path.
    /// </summary>
    private static string Damaged(string root, byte[] found, byte[] written, int times, string? source = null)
    {
        Assert.Equal(found.Length, written.Length);
        var bytes = File.ReadAllBytes(source ?? FixturePath);
        var count = 0;
        for (var at = bytes.AsSpan().IndexOf(found); at >= 0; at = bytes.AsSpan().IndexOf(found))
        {
            written.CopyTo(bytes, at);
            count++;
        }
        Assert.Equal(times, count);
        var path = Path.Combine(root, Path.GetFileName(source ?? FixturePath));
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>Run <paramref name="test"/> on a server of its own over what <paramref name="write"/> writes.</summary>
    private static async Task WithServerOver(Func<string, string> write, Func<McpClient, string, Task> test)
    {
        string root = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), "ILens-stored-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            string path = write(root);
            await using McpClient client = await ILensServerFixture.ConnectAsync(new StdioClientTransport(new StdioClientTransportOptions
            {
                Name = "ILens-stored-attributes",
                Command = ILensServerFixture.ResolveILensExecutable(),
                Arguments = ["--allow-root", root],
            }));
            await test(client, path);
        }
        finally
        {
            await ILensServerFixture.DeleteWhenReleased(root);
        }
    }

    private static string FixturePath => Path.Combine(AppContext.BaseDirectory, "StoredAttributes.dll");

    /// <summary>InterfaceShapes, which allows unsafe code and writes no security attribute.</summary>
    private static string UnsafePath => Path.Combine(AppContext.BaseDirectory, "InterfaceShapes.dll");

    private static string NoConstructor(string type) =>
        $"Not checked: whether {type} goes through .ctor where applied_to lists it; the compiler stores no constructor for it";

    private static string NotReadSecurity(string whoSets, string member, string listed) =>
        $"Not checked: whether {whoSets} {member} where applied_to lists {listed}; ILens does not read what declarative security sets";

    private static async Task<string> Analyze(McpClient client, string assembly, string typeName, string kind,
        string? memberName = null)
    {
        var arguments = new Dictionary<string, object?>
        {
            ["assembly"] = assembly,
            ["type_name"] = typeName,
            ["kind"] = kind,
        };
        if (memberName is not null)
            arguments["member_name"] = memberName;
        CallToolResult result = await client.CallToolAsync("analyze", arguments);
        string text = string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));
        Assert.True(result.IsError != true, $"analyze returned an error: {text}");
        return text;
    }
}
