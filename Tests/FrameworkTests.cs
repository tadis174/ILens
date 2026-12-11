using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Tests;

/// <summary>
/// End-to-end tests for the framework the reference search takes for an assembly. Windows' own
/// .NET Framework folder stands for the folder of an old framework, such as a Unity game's
/// library folder: it holds a System.Runtime.dll of version 4.0.0.0 that lacks AssemblyName and
/// BindingFlags, and a netstandard.dll that leads to its mscorlib. ModernUser, built for .NET 10,
/// is read against the installed .NET with such a folder among the allow-roots, and against a
/// folder that holds a .NET runtime of its own where one is; CallShapes, built for .NET
/// Standard, is still read against the old framework. A stand-in older than the version an
/// assembly for .NET references gives way to the installed runtime's file, and an assembly for the
/// .NET Framework is never given a file of a .NET runtime's folder. Where a class comes from is read from the
/// error for a member the class declares and an enum of the assembly inherits, which names the
/// file the class was read from. The same folder's C++/CLI library pins how uses writes a
/// function whose parameters carry modifiers.
/// </summary>
public sealed class FrameworkTests : IClassFixture<FrameworkTests.OldFrameworkFixture>
{
    /// <summary>The .NET Framework's own folder, which every Windows ILens runs on holds.</summary>
    private static readonly string OldFramework = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Microsoft.NET", "Framework64", "v4.0.30319");

    private const string NeedsOldFramework = "the .NET Framework's folder under the Windows folder";

    private static readonly string ModernUser = Path.Combine(AppContext.BaseDirectory, "ModernUser.dll");
    private static readonly string CallShapes = Path.Combine(AppContext.BaseDirectory, "CallShapes.dll");

    /// <summary>The folder of the .NET runtime the tests run on.</summary>
    private static readonly string Runtime = Path.GetDirectoryName(typeof(object).Assembly.Location)!;

    private readonly OldFrameworkFixture _old;

    public FrameworkTests(OldFrameworkFixture old) => _old = old;

    /// <summary>
    /// One server whose allow-roots are the test output, its References folder, which holds
    /// ExternalLib, and the .NET Framework's folder.
    /// </summary>
    public sealed class OldFrameworkFixture : IAsyncLifetime
    {
        public McpClient Client { get; private set; } = null!;

        public async Task InitializeAsync()
        {
            if (!OperatingSystem.IsWindows())
                return;
            if (!File.Exists(Path.Combine(OldFramework, "System.Runtime.dll")))
                throw new InvalidOperationException($"No System.Runtime.dll in {OldFramework}, the old framework these tests read against.");
            Client = await StartServer("ILens-old-framework", OldFramework);
        }

        public async Task DisposeAsync()
        {
            if (Client is not null)
                await Client.DisposeAsync();
        }
    }

    [WindowsFact(NeedsOldFramework)]
    public async Task AnAssemblyForNet_BesideAnOldFramework_IsReadAgainstTheInstalledRuntime()
    {
        string file = await EnumComesFrom(_old.Client, ModernUser, "ModernUser.Shade");

        Assert.StartsWith(Path.GetDirectoryName(Runtime)! + Path.DirectorySeparatorChar, file, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(Path.DirectorySeparatorChar + "System.Private.CoreLib.dll", file, StringComparison.OrdinalIgnoreCase);
    }

    // The old framework's System.Runtime holds no BindingFlags, so code read against it writes the
    // flags as a number, (BindingFlags)60.
    [WindowsFact(NeedsOldFramework)]
    public async Task Decompile_OfAnAssemblyForNet_BesideAnOldFramework_WritesFlagsByName()
    {
        Assert.Contains(
            "public const BindingFlags Everything = BindingFlags.Instance | BindingFlags.Static | " +
            "BindingFlags.Public | BindingFlags.NonPublic;",
            await Ask(_old.Client, "decompile", new()
            {
                ["assembly"] = ModernUser,
                ["type_name"] = "ModernUser.Lookup",
            }));
    }

    // The interface names AssemblyName through netstandard, which the old framework's file leads
    // to its mscorlib, and the class through System.Runtime, whose old file lacks it: read against
    // the old framework, the two do not match, and the answer names no interface member.
    [WindowsFact(NeedsOldFramework)]
    public async Task Implements_OfAnAssemblyForNet_BesideAnOldFramework_NamesTheMemberOfALibraryForNetStandard()
    {
        Assert.Equal(
            "1 interface member implemented by ModernUser.VersionLabel.Label(AssemblyName) [declared]:\n" +
            "ExternalLib.Versions.IVersionLabel.Label(AssemblyName)",
            await Ask(_old.Client, "analyze", new()
            {
                ["assembly"] = ModernUser,
                ["type_name"] = "ModernUser.VersionLabel",
                ["member_name"] = "Label",
                ["kind"] = "implements",
            }));
    }

    // A library for .NET Standard runs on either kind of framework, and the search's choice stands.
    [WindowsFact(NeedsOldFramework)]
    public async Task AnAssemblyForNetStandard_BesideAnOldFramework_IsReadAgainstIt()
    {
        Assert.Equal(
            Path.Combine(OldFramework, "mscorlib.dll"),
            await EnumComesFrom(_old.Client, CallShapes, "CallShapes.Constraints.Hue"),
            ignoreCase: true);
    }

    // A folder that holds a .NET runtime as new as the assembly's, as a game's that runs on .NET
    // does, still supplies its framework.
    [Fact]
    public async Task AnAssemblyForNet_BesideAFolderWithANetRuntime_IsReadAgainstThatRuntime()
    {
        string root = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), "ILens-runtime-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            foreach (string name in new[] { "System.Private.CoreLib.dll", "System.Runtime.dll" })
                File.Copy(Path.Combine(Runtime, name), Path.Combine(root, name));
            await using var client = await StartServer("ILens-runtime-folder", root);

            Assert.Equal(
                Path.Combine(root, "System.Private.CoreLib.dll"),
                await EnumComesFrom(client, ModernUser, "ModernUser.Shade"),
                ignoreCase: true);
        }
        finally
        {
            await ILensServerFixture.DeleteWhenReleased(root);
        }
    }

    // A folder of the .NET Framework's stand-ins without a core library, here the old framework's
    // System.Runtime alone, which holds no BindingFlags: its file is older than the one the
    // assembly references, so the installed runtime's is read in its place.
    [WindowsFact(NeedsOldFramework)]
    public async Task AnAssemblyForNet_BesideAStandInOlderThanItsReference_IsReadAgainstTheInstalledRuntime()
    {
        string root = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), "ILens-stand-ins-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            File.Copy(Path.Combine(OldFramework, "System.Runtime.dll"), Path.Combine(root, "System.Runtime.dll"));
            await using var client = await StartServer("ILens-stand-ins", root);

            Assert.Contains(
                "public const BindingFlags Everything = BindingFlags.Instance | BindingFlags.Static | " +
                "BindingFlags.Public | BindingFlags.NonPublic;",
                await Ask(client, "decompile", new()
                {
                    ["assembly"] = ModernUser,
                    ["type_name"] = "ModernUser.Lookup",
                }));
        }
        finally
        {
            await ILensServerFixture.DeleteWhenReleased(root);
        }
    }

    // The .NET SDK's folder of .NET Framework stand-ins, read for an assembly built for .NET 10,
    // makes the decompiler fail on this method with a NullReferenceException. The newest SDK's
    // folder is taken; any SDK's holds such stand-ins.
    [Fact]
    public async Task Decompile_OfAnAssemblyForNet_BesideTheSdksNetFrameworkStandIns_WritesTheCode()
    {
        string sdks = Path.GetFullPath(Path.Combine(Runtime, "..", "..", "..", "sdk"));
        string standIns = Directory.GetDirectories(sdks)
            .Where(sdk => Directory.Exists(Path.Combine(sdk, "TestHostNetFramework")))
            .OrderByDescending(sdk => Version.TryParse(Path.GetFileName(sdk).Split('-')[0], out var version)
                ? version : new Version(0, 0))
            .Select(sdk => Path.Combine(sdk, "TestHostNetFramework"))
            .FirstOrDefault()
            ?? throw new InvalidOperationException($"No SDK under {sdks} holds TestHostNetFramework.");
        await using var client = await StartServer("ILens-sdk-stand-ins", standIns);

        string text = await Ask(client, "decompile", new()
        {
            ["assembly"] = Path.Combine(AppContext.BaseDirectory, "InterfaceShapes.dll"),
            ["type_name"] = "InterfaceShapes.Params.Caller",
            ["member_name"] = "Expanded",
        });
        Assert.StartsWith("// InterfaceShapes.Params.Caller.Expanded(", text);
    }

    // For an assembly built for the .NET Framework, the reference search ends in a .NET runtime's
    // folder, ILens's own or the installed .NET's, which holds .NET's
    // System.Runtime.CompilerServices.Unsafe and not the package's: the library stays unread, and
    // the answer says so. A machine whose Global Assembly Cache holds the package's 6.0.0.0 would
    // supply it from there.
    [Fact]
    public async Task AnAssemblyForNetFramework_CallingALibraryNotBesideIt_SaysTheLibraryWasNotLoaded()
    {
        string root = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), "ILens-own-runtime-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            string assembly = SameNameCallsAssembly.Write(root, unsafeFromItsPackage: true);
            await using var client = await ILensServerFixture.ConnectAsync(new StdioClientTransport(
                new StdioClientTransportOptions
                {
                    Name = "ILens-own-runtime",
                    Command = ILensServerFixture.ResolveILensExecutable(),
                    Arguments = ["--allow-root", root],
                }));

            Assert.Equal(
                "1 symbol used by Calls.User.Add(ref int) [declared]:\n" +
                "System.Runtime.CompilerServices.Unsafe.Add<int>(ref int, int)\n" +
                "Not checked: whether ref on a method of System.Runtime.CompilerServices.Unsafe is out, in or " +
                "ref readonly; ILens could not load System.Runtime.CompilerServices.Unsafe, Version=6.0.0.0",
                await ByReferenceUseTests.Uses(client, assembly, "Add", "Calls.User"));
        }
        finally
        {
            await ILensServerFixture.DeleteWhenReleased(root);
        }
    }

    // ISymWrapper.dll, a C++/CLI library of the .NET Framework's folder, passes its native helper
    // class's this pointer to functions whose parameters carry modopt(IsConst) twice. What a
    // method uses reads its calls in the decompiler's type system, which drops such markers, and
    // still writes the functions with them, as find_methods does.
    [WindowsFact(NeedsOldFramework)]
    public async Task Uses_WritesACPlusPlusFunctionWithItsParametersMarkers_AsFindMethodsDoes()
    {
        string library = Path.Combine(OldFramework, "ISymWrapper.dll");
        const string Pointer = "PinHolder* modopt(System.Runtime.CompilerServices.IsConst) modopt(System.Runtime.CompilerServices.IsConst)";

        string uses = await Ask(_old.Client, "analyze", new()
        {
            ["assembly"] = library,
            ["type_name"] = "System.Diagnostics.SymbolStore.SymMethod",
            ["member_name"] = "GetRanges",
            ["kind"] = "uses",
        });
        string methods = await Ask(_old.Client, "find_methods", new()
        {
            ["assembly"] = library,
            ["type_name"] = "<Module>",
            ["name_contains"] = "PinHolder.{dtor}",
            ["accessibility"] = "all",
        });

        Assert.Contains($"\n<Module>.PinHolder.{{dtor}}({Pointer})\n", uses);
        Assert.Contains($"<Module>.PinHolder.{{dtor}}({Pointer}) →", methods);
    }

    /// <summary>
    /// The file System.Enum was read from for <paramref name="assembly"/>, as the error for
    /// HasFlag on its enum <paramref name="enumName"/> names it.
    /// </summary>
    private static async Task<string> EnumComesFrom(McpClient client, string assembly, string enumName)
    {
        const string Marker = "System.Enum comes from ";
        string text = await Ask(client, "decompile", new()
        {
            ["assembly"] = assembly,
            ["type_name"] = enumName,
            ["member_name"] = "HasFlag",
        });
        int at = text.IndexOf(Marker, StringComparison.Ordinal);
        Assert.True(at >= 0, text);
        return text[(at + Marker.Length)..].TrimEnd('.');
    }

    /// <summary>
    /// A server whose allow-roots are the test output, its References folder and
    /// <paramref name="framework"/>, in that order.
    /// </summary>
    private static async Task<McpClient> StartServer(string name, string framework) =>
        await ILensServerFixture.ConnectAsync(new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = name,
            Command = ILensServerFixture.ResolveILensExecutable(),
            Arguments =
            [
                "--allow-root", AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar),
                "--allow-root", Path.Combine(AppContext.BaseDirectory, "References"),
                "--allow-root", framework,
            ],
        }));

    /// <summary>The text of a tool's answer, an error's included.</summary>
    private static async Task<string> Ask(McpClient client, string toolName, Dictionary<string, object?> arguments)
    {
        CallToolResult result = await client.CallToolAsync(toolName, arguments);
        return string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));
    }
}
