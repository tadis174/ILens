using System.Runtime.InteropServices;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Tests;

/// <summary>
/// End-to-end tests for System.Object as the last level of every lookup by name: a name a type
/// does not declare and object does means object's member, which another assembly defines, so the
/// answer is the error that names its file and the type's explicit implementations of the name,
/// and an extension method of the name answers only with a hint none of object's members of the
/// name fits, as C# binds it only where object's member does not fit the call. A type's own
/// generic method of such a name stays its plain name's, a hint names the explicit implementations
/// it fits, and analyze through a type of another library the assembly does not name says so.
/// Beside them, the errors that say what a question searched or why nothing came of it: a hint
/// through another library's type that fits no method or constructor of the name, or whose library
/// was not read, an argument of a tool that takes none, and a file that is no .NET assembly. The
/// fixtures are the namespace CallShapes.ObjectNames in Tests/Fixtures/CallShapes/ObjectNames.cs,
/// CallShapes' Settings, ExternalLib's Kettle with ExternalUser's KettleExtensions, read by the
/// server that holds ExternalLib and by the one that does not, ExternalLib's Bevel and Sleeve with
/// ExternalUser's GripReader, read by the server that holds ExternalLib, the program database and
/// dependency file of the test output, and a native library of the runtime the tests run on.
/// </summary>
public sealed class ObjectMemberTests : IClassFixture<ILensServerFixture>, IClassFixture<ReferencesServerFixture>
{
    private const string Ns = "CallShapes.ObjectNames";

    private readonly ILensServerFixture _server;
    private readonly ReferencesServerFixture _references;
    private readonly string _fixtures;
    private readonly string _callShapesPath;

    public ObjectMemberTests(ILensServerFixture server, ReferencesServerFixture references)
    {
        _server = server;
        _references = references;
        _fixtures = Path.GetDirectoryName(_server.AssemblyPath)!;
        _callShapesPath = Path.Combine(_fixtures, "CallShapes.dll");
    }

    // The core library the decompiler finds for CallShapes depends on the machine, so the file is
    // matched by its name alone.
    [Theory]
    [InlineData("decompile", $"{Ns}.Gadget", "ToString", "System.Object.ToString()")]
    [InlineData("decompile", $"{Ns}.Gadget", "Equals", "System.Object.Equals(object), System.Object.Equals(object, object)")]
    [InlineData("used_by", $"{Ns}.Gadget", "Equals", "System.Object.Equals(object), System.Object.Equals(object, object)")]
    [InlineData("call_sites", $"{Ns}.Gadget", "ToString", "System.Object.ToString()")]
    [InlineData("decompile", "CallShapes.Settings", "GetHashCode", "System.Object.GetHashCode()")]
    public async Task ANameOnlySystemObjectDeclares_MeansObjectsMember_AndNamesItsFile(
        string question, string typeName, string memberName, string inherited)
    {
        var arguments = new Dictionary<string, object?>
        {
            ["assembly"] = _callShapesPath,
            ["type_name"] = typeName,
            ["member_name"] = memberName,
        };
        if (question != "decompile")
            arguments["kind"] = question;
        var (isError, text) = await CallTool(_server.Client, question == "decompile" ? "decompile" : "analyze", arguments);
        Assert.True(isError);
        Assert.StartsWith(
            $"Error: ArgumentException: {typeName} inherits {inherited} from a base class this assembly does not define; " +
            "System.Object comes from ", text);
        Assert.EndsWith(".dll.", text);
    }

    // object's ToString() does not fit (Gadget, string), so the extension method answers.
    [Fact]
    public async Task AHintObjectsMembersDoNotFit_FindsTheExtensionMethodOfTheName()
    {
        Assert.Equal(
            $"1 call to {Ns}.GadgetExtensions.ToString(Gadget, string):\n{Ns}.GadgetCallers.Formatted(Gadget)\n" +
            "  GadgetExtensions.ToString(gadget, \"x\")",
            await CallToolText(_server.Client, "analyze", new()
            {
                ["assembly"] = _callShapesPath,
                ["type_name"] = $"{Ns}.Gadget",
                ["member_name"] = "ToString",
                ["parameter_types"] = new[] { "Gadget", "string" },
                ["kind"] = "call_sites",
            }));
    }

    // Through List<int>, a type of another library, ToString means object's method as well: decompile
    // answers where the type comes from, as for any of its members, used_by answers for
    // System.Object.ToString(), which the code names, and the hint reaches the extension method.
    [Fact]
    public async Task ThroughAnotherLibrarysType_ANameOnlySystemObjectDeclares_MeansObjectsMember()
    {
        var (isError, text) = await CallTool(_server.Client, "decompile", new()
        {
            ["assembly"] = _callShapesPath,
            ["type_name"] = "System.Collections.Generic.List<>",
            ["member_name"] = "ToString",
        });
        Assert.True(isError);
        Assert.StartsWith(
            "Error: ArgumentException: System.Collections.Generic.List<> is not defined in this assembly; it comes from ", text);

        var users = await CallToolText(_server.Client, "analyze", new()
        {
            ["assembly"] = _callShapesPath,
            ["type_name"] = "System.Collections.Generic.List<>",
            ["member_name"] = "ToString",
            ["kind"] = "used_by",
        });
        Assert.Matches(@"^\d+ users? of System\.Object\.ToString\(\):\n", users);
        Assert.Contains($"\n{Ns}.ListCallers.Plain(List<int>)", users);
        Assert.DoesNotContain("ListCallers.Formatted", users);

        Assert.Equal(
            $"1 user of {Ns}.ListExtensions.ToString(List<int>, string) [extension method on System.Collections.Generic.List<int>]:\n" +
            $"{Ns}.ListCallers.Formatted(List<int>)",
            await CallToolText(_server.Client, "analyze", new()
            {
                ["assembly"] = _callShapesPath,
                ["type_name"] = "System.Collections.Generic.List<>",
                ["member_name"] = "ToString",
                ["parameter_types"] = new[] { "List<int>", "string" },
                ["kind"] = "used_by",
            }));
    }

    // CallShapes names no SortedSet<T>, so none of its code uses one, which the answer says, rather
    // than listing the users of the System.Object.ToString() that SortedSet<T> inherits.
    [Fact]
    public async Task UsedBy_ThroughAnotherLibrarysTypeTheAssemblyDoesNotName_SaysItDoesNotNameIt()
    {
        Assert.Equal(
            "No users of System.Collections.Generic.SortedSet<>.ToString\n" +
            "This assembly neither defines nor references a type of that name.",
            await CallToolText(_server.Client, "analyze", new()
            {
                ["assembly"] = _callShapesPath,
                ["type_name"] = "System.Collections.Generic.SortedSet<>",
                ["member_name"] = "ToString",
                ["kind"] = "used_by",
            }));
    }

    // Kettle declares Pour(int), and ExternalUser the extension method Pour(Kettle, string), which
    // a hint names with its receiver; (string) fits neither.
    [Fact]
    public async Task Decompile_AHintThroughAnotherLibrarysTypeThatFitsNoMethod_NamesTheMethodsOfTheName()
    {
        var (isError, text) = await CallTool(_references.Client, "decompile", new()
        {
            ["assembly"] = Path.Combine(_fixtures, "ExternalUser.dll"),
            ["type_name"] = "ExternalLib.Extended.Kettle",
            ["member_name"] = "Pour",
            ["parameter_types"] = new[] { "string" },
        });
        Assert.True(isError);
        Assert.Equal(
            "Error: ArgumentException: No overload of 'Pour' through ExternalLib.Extended.Kettle matches parameter types " +
            "(string). Available: ExternalLib.Extended.Kettle.Pour(int), ExternalUser.Extended.KettleExtensions.Pour(Kettle, string).",
            text);
    }

    // The server that does not hold ExternalLib knows only the members ExternalUser references on
    // Kettle, so nothing shows that (string) fits none of Kettle's methods, and the error names
    // where Kettle comes from, as it does without an extension method of the name.
    [Fact]
    public async Task Decompile_AHintThroughAnotherLibrarysTypeWhoseLibraryIsNotRead_SaysWhereItComesFrom()
    {
        var (isError, text) = await CallTool(_server.Client, "decompile", new()
        {
            ["assembly"] = Path.Combine(_fixtures, "ExternalUser.dll"),
            ["type_name"] = "ExternalLib.Extended.Kettle",
            ["member_name"] = "Pour",
            ["parameter_types"] = new[] { "string" },
        });
        Assert.True(isError);
        Assert.Equal(
            "Error: ArgumentException: ExternalLib.Extended.Kettle is not defined in this assembly; it comes from " +
            "ExternalLib, Version=1.0.0.0.",
            text);
    }

    // CallShapes declares no extension method named Add, and List<T>'s Add(T) does not take three
    // strings, so the error names the type's methods rather than where the type comes from.
    [Fact]
    public async Task Decompile_AHintThroughAnotherLibrarysTypeThatFitsNoMethod_WithoutAnExtensionMethodOfTheName()
    {
        var (isError, text) = await CallTool(_server.Client, "decompile", new()
        {
            ["assembly"] = _callShapesPath,
            ["type_name"] = "System.Collections.Generic.List<>",
            ["member_name"] = "Add",
            ["parameter_types"] = new[] { "string", "string", "string" },
        });
        Assert.True(isError);
        Assert.Equal(
            "Error: ArgumentException: No overload of 'Add' through System.Collections.Generic.List<> matches parameter types " +
            "(string, string, string). Available: System.Collections.Generic.List<>.Add(T).",
            text);
    }

    // A name with type parameters in brackets selects List<T>'s ConvertAll<TOutput>, which does not
    // take a string either.
    [Theory]
    [InlineData("ConvertAll<TOutput>")]
    [InlineData("ConvertAll<>")]
    public async Task Decompile_AHintThroughAnotherLibrarysTypeThatFitsNoMethod_ByANameWithTypeParameters(string memberName)
    {
        var (isError, text) = await CallTool(_server.Client, "decompile", new()
        {
            ["assembly"] = _callShapesPath,
            ["type_name"] = "System.Collections.Generic.List<>",
            ["member_name"] = memberName,
            ["parameter_types"] = new[] { "string" },
        });
        Assert.True(isError);
        Assert.Equal(
            $"Error: ArgumentException: No overload of '{memberName}' through System.Collections.Generic.List<> matches " +
            "parameter types (string). Available: System.Collections.Generic.List<>.ConvertAll<TOutput>(Converter<T, TOutput>).",
            text);
    }

    // Sleeve declares Sleeve(string) over Spindle, whose constructor takes nothing: a constructor
    // is looked for on the type alone, so neither Spindle's nor object's fits or is listed.
    [Theory]
    [InlineData(".ctor", 0, null, "0 parameter(s)")]
    [InlineData("Sleeve", null, "bool", "parameter types (bool)")]
    public async Task Decompile_AHintThroughAnotherLibrarysTypeThatFitsNoConstructor_NamesTheTypesOwnConstructors(
        string memberName, int? parameterCount, string? parameterType, string described)
    {
        var arguments = new Dictionary<string, object?>
        {
            ["assembly"] = Path.Combine(_fixtures, "ExternalUser.dll"),
            ["type_name"] = "ExternalLib.Inherited.Sleeve",
            ["member_name"] = memberName,
        };
        if (parameterCount is not null)
            arguments["parameter_count"] = parameterCount;
        if (parameterType is not null)
            arguments["parameter_types"] = new[] { parameterType };
        var (isError, text) = await CallTool(_references.Client, "decompile", arguments);
        Assert.True(isError);
        Assert.Equal(
            $"Error: ArgumentException: No overload of '{memberName}' through ExternalLib.Inherited.Sleeve matches {described}. " +
            "Available: ExternalLib.Inherited.Sleeve..ctor(string).",
            text);
    }

    // Tally implements Equals and GetHashCode only explicitly, so the plain name means object's
    // method, as C# binds it, and the error names the explicit implementation, which its full name
    // reaches.
    [Theory]
    [InlineData("GetHashCode", "System.Object.GetHashCode()",
        $"System.Collections.Generic.IEqualityComparer<{Ns}.Tally>.GetHashCode(Tally)")]
    [InlineData("Equals", "System.Object.Equals(object), System.Object.Equals(object, object)",
        $"System.Collections.Generic.IEqualityComparer<{Ns}.Tally>.Equals(Tally, Tally)")]
    public async Task ANameOnlySystemObjectDeclaresOrdinarily_NamesTheExplicitImplementationsOfTheName(
        string memberName, string inherited, string implemented)
    {
        var (isError, text) = await CallTool(_server.Client, "decompile", new()
        {
            ["assembly"] = _callShapesPath,
            ["type_name"] = $"{Ns}.Tally",
            ["member_name"] = memberName,
        });
        Assert.True(isError);
        Assert.StartsWith(
            $"Error: ArgumentException: {Ns}.Tally inherits {inherited} from a base class this assembly does not define; " +
            "System.Object comes from ", text);
        Assert.EndsWith($".dll; {Ns}.Tally implements {implemented} explicitly, which the full name reaches.", text);

        var fullName = implemented[..implemented.IndexOf('(')];
        Assert.StartsWith($"// {Ns}.Tally.{implemented} → ", await CallToolText(_server.Client, "decompile", new()
        {
            ["assembly"] = _callShapesPath,
            ["type_name"] = $"{Ns}.Tally",
            ["member_name"] = fullName,
        }));
    }

    // A hint names a method, so the error names the explicit implementations it fits: (object) fits
    // object's Equals(object) and not IEqualityComparer<Tally>.Equals(Tally, Tally), which two
    // parameters fit beside object's static Equals(object, object).
    [Fact]
    public async Task AHintNamesTheExplicitImplementationsItFits()
    {
        var (isError, text) = await CallTool(_server.Client, "decompile", new()
        {
            ["assembly"] = _callShapesPath,
            ["type_name"] = $"{Ns}.Tally",
            ["member_name"] = "Equals",
            ["parameter_types"] = new[] { "object" },
        });
        Assert.True(isError);
        Assert.StartsWith(
            $"Error: ArgumentException: {Ns}.Tally inherits System.Object.Equals(object) from a base class this " +
            "assembly does not define; System.Object comes from ", text);
        Assert.EndsWith(".dll.", text);

        (isError, text) = await CallTool(_server.Client, "decompile", new()
        {
            ["assembly"] = _callShapesPath,
            ["type_name"] = $"{Ns}.Tally",
            ["member_name"] = "Equals",
            ["parameter_count"] = 2,
        });
        Assert.True(isError);
        Assert.StartsWith(
            $"Error: ArgumentException: {Ns}.Tally inherits System.Object.Equals(object, object) from a base class this " +
            "assembly does not define; System.Object comes from ", text);
        Assert.EndsWith(
            $".dll; {Ns}.Tally implements System.Collections.Generic.IEqualityComparer<{Ns}.Tally>.Equals(Tally, Tally) " +
            "explicitly, which the full name reaches.", text);
    }

    // Matcher's only Equals is Equals<T>(T), which C# binds for matcher.Equals(1) before object's
    // Equals: object's methods do not make the plain name mean the methods without type
    // parameters. Through ExternalLib's Bevel the same holds for Protractor's Equals<T>(T).
    [Fact]
    public async Task AGenericMethodNamedLikeAMemberOfSystemObject_IsReachedByItsPlainName()
    {
        Assert.StartsWith($"// {Ns}.Matcher.Equals<T>(T) → bool\n", await CallToolText(_server.Client, "decompile", new()
        {
            ["assembly"] = _callShapesPath,
            ["type_name"] = $"{Ns}.Matcher",
            ["member_name"] = "Equals",
        }));
        Assert.Equal(
            $"1 user of {Ns}.Matcher.Equals<T>(T) [declared]:\n{Ns}.MatcherCallers.Same(Matcher)",
            await CallToolText(_server.Client, "analyze", new()
            {
                ["assembly"] = _callShapesPath,
                ["type_name"] = $"{Ns}.Matcher",
                ["member_name"] = "Equals",
                ["kind"] = "used_by",
            }));
        Assert.Equal(
            "1 user of ExternalLib.Inherited.Protractor.Equals<>(!!0):\nExternalUser.Inherited.GripReader.Read(Bevel)",
            await CallToolText(_references.Client, "analyze", new()
            {
                ["assembly"] = Path.Combine(_fixtures, "ExternalUser.dll"),
                ["type_name"] = "ExternalLib.Inherited.Bevel",
                ["member_name"] = "Equals",
                ["kind"] = "used_by",
            }));
    }

    // CallShapes names no SortedSet<T>, so its name finds no type, with a hint as without one.
    [Fact]
    public async Task Decompile_AHintThroughATypeTheAssemblyDoesNotName_FindsNoType()
    {
        var (isError, text) = await CallTool(_server.Client, "decompile", new()
        {
            ["assembly"] = _callShapesPath,
            ["type_name"] = "System.Collections.Generic.SortedSet<>",
            ["member_name"] = "Add",
            ["parameter_types"] = new[] { "string", "string", "string" },
        });
        Assert.True(isError);
        Assert.Equal("Error: ArgumentException: Type not found: System.Collections.Generic.SortedSet<>.", text);
    }

    [Fact]
    public async Task AnArgumentOfAToolThatTakesNone_SaysThatItTakesNone()
    {
        var (isError, text) = await CallTool(_server.Client, "list_allowed_roots", new() { ["verbose"] = true });
        Assert.True(isError);
        Assert.Equal(
            "Error: ArgumentException: Unknown argument 'verbose' for tool 'list_allowed_roots'. It takes no arguments.",
            text);
    }

    [Theory]
    [InlineData("Tests.pdb", "is not a .NET assembly: it holds metadata alone, as a program database does.")]
    [InlineData("Tests.deps.json", "is not a .NET assembly ILens can read: Unknown file format.")]
    public async Task AFileThatIsNoAssembly_GetsASentenceSayingSo(string file, string reason)
    {
        var path = Path.Combine(_fixtures, file);
        var (isError, text) = await CallTool(_server.Client, "find_types", new() { ["assembly"] = path });
        Assert.True(isError);
        Assert.Equal($"Error: ArgumentException: {path} {reason}", text);
    }

    // Files the test writes under the allowed root: a ZIP archive, as a NuGet package is; the smallest
    // file the decompiler's reader takes for a single-file bundle, the manifest's offset before the
    // bundle signature and a manifest of version 1 with no files; 64 zero bytes, which the reader of
    // PE files takes for an object file of no machine; and the header of an x64 object file, which
    // keeps the native library's sentence.
    [Theory]
    [InlineData("Package.nupkg",
        "is not a .NET assembly: it is a ZIP archive, such as a NuGet package; unpack it and inspect the assemblies it holds.")]
    [InlineData("Bundle.exe",
        "is not a .NET assembly: it is a single-file application, which bundles its assemblies into the program file; inspect them where it was built, or extract them first.")]
    [InlineData("Zeros.dll", "is not a .NET assembly ILens can read: Unknown file format.")]
    [InlineData("Object.obj", "is not a .NET assembly: it holds no .NET metadata, as a native library does.")]
    public async Task AFileThatHoldsNoAssemblyOfItsOwn_GetsASentenceSayingWhatItIs(string file, string reason)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_fixtures, "NoAssemblyOfItsOwn")).FullName;
        var path = Path.Combine(folder, file);
        File.Delete(path);
        switch (file)
        {
            case "Package.nupkg":
                using (var archive = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create))
                using (var entry = new StreamWriter(archive.CreateEntry("readme.txt").Open()))
                    entry.Write("text");
                break;
            case "Bundle.exe":
                using (var writer = new BinaryWriter(File.Create(path)))
                {
                    byte[] signature =
                    [
                        0x8B, 0x12, 0x02, 0xB9, 0x6A, 0x61, 0x20, 0x38, 0x72, 0x7B, 0x93, 0x02, 0x14, 0xD7, 0xA0, 0x32,
                        0x13, 0xF5, 0xB9, 0xE6, 0xEF, 0xAE, 0x33, 0x18, 0xEE, 0x3B, 0x2D, 0xCE, 0x24, 0xB3, 0x6A, 0xAE,
                    ];
                    writer.Write(8L + signature.Length);
                    writer.Write(signature);
                    writer.Write(1u);
                    writer.Write(0u);
                    writer.Write(0);
                    writer.Write("bundle");
                }
                break;
            case "Object.obj":
                var header = new byte[64];
                header[0] = 0x64;   // IMAGE_FILE_MACHINE_AMD64, 0x8664, little-endian
                header[1] = 0x86;
                File.WriteAllBytes(path, header);
                break;
            default:
                File.WriteAllBytes(path, new byte[64]);
                break;
        }
        var (isError, text) = await CallTool(_server.Client, "find_types", new() { ["assembly"] = path });
        Assert.True(isError);
        Assert.Equal($"Error: ArgumentException: {path} {reason}", text);
    }

    // A native library of the runtime the tests run on, copied under the allowed root.
    [Fact]
    public async Task ANativeLibrary_GetsASentenceSayingItIsNoAssembly()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_fixtures, "NativeLibrary")).FullName;
        // The runtime's host library, as each system names a native library: an ELF file on Linux
        // and a Mach-O file on macOS.
        var name = OperatingSystem.IsWindows() ? "hostpolicy.dll"
            : OperatingSystem.IsMacOS() ? "libhostpolicy.dylib"
            : "libhostpolicy.so";
        var path = Path.Combine(folder, name);
        File.Copy(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), name), path, overwrite: true);
        var (isError, text) = await CallTool(_server.Client, "find_types", new() { ["assembly"] = path });
        Assert.True(isError);
        Assert.Equal(
            $"Error: ArgumentException: {path} is not a .NET assembly: it holds no .NET metadata, as a native library does.",
            text);
    }

    private static async Task<string> CallToolText(McpClient client, string toolName, Dictionary<string, object?> arguments)
    {
        var (isError, text) = await CallTool(client, toolName, arguments);
        Assert.False(isError, $"Tool '{toolName}' returned an error: {text}");
        return text;
    }

    private static async Task<(bool IsError, string Text)> CallTool(
        McpClient client, string toolName, Dictionary<string, object?> arguments)
    {
        CallToolResult result = await client.CallToolAsync(toolName, arguments);
        return (result.IsError == true,
            string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text)));
    }
}
