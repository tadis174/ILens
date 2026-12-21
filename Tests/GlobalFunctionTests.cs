using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Tests;

/// <summary>
/// End-to-end tests for the functions and variables a C++/CLI library writes outside any class,
/// which it keeps on the global type <c>&lt;Module&gt;</c>: the global type itself counts as
/// compiler-generated, but its members are judged by their own names, so each tool lists the
/// functions the code wrote and leaves out what the compiler and its runtime added beside them,
/// and the helper types in C++/CLI's namespaces beginning with '&lt;' count as generated.
/// GlobalFunctionAssembly writes the library, since no C# compiler puts members on the global
/// type.
/// </summary>
public sealed class GlobalFunctionTests : IClassFixture<ILensServerFixture>
{
    private readonly ILensServerFixture _server;

    public GlobalFunctionTests(ILensServerFixture server) => _server = server;

    [Fact]
    public async Task FindMethods_ListsTheFunctionsOnTheGlobalType_AndLeavesOutWhatTheCompilerAdded()
    {
        var path = GlobalFunctionAssembly.Write();
        try
        {
            Assert.Equal(
                "6 methods:\n" +
                "static <Module>.Native.?A0x1f2e3d4c.Shift(int) → int\n" +
                "static <Module>.Native.Values.Compute(int) → int\n" +
                "static <Module>.Native.Values.Make() → Gadget\n" +
                "Native.Gadget..ctor() → void\n" +
                "Native.Gadget.Dispose() → void\n" +
                "Native.Gadget.Run() → int",
                await CallToolText("find_methods", new() { ["assembly"] = path, ["accessibility"] = "all" }));

            // The static constructor, the runtime's helper and the variable's initializer.
            Assert.Equal(
                "9 methods:\n" +
                "static <Module>..cctor() → void\n" +
                "static <Module>.<CrtImplementationDetails>.LanguageSupport.Initialize() → void\n" +
                "static <Module>.?A0x1f2e3d4c.??__E?A0x1f2e3d4c@Limit@Native@@YMXXZ() → void\n" +
                "static <Module>.Native.?A0x1f2e3d4c.Shift(int) → int\n" +
                "static <Module>.Native.Values.Compute(int) → int\n" +
                "static <Module>.Native.Values.Make() → Gadget\n" +
                "Native.Gadget..ctor() → void\n" +
                "Native.Gadget.Dispose() → void\n" +
                "Native.Gadget.Run() → int",
                await CallToolText("find_methods",
                    new() { ["assembly"] = path, ["accessibility"] = "all", ["include_compiler_generated"] = true }));
        }
        finally
        {
            GlobalFunctionAssembly.TryDelete(path);
        }
    }

    [Fact]
    public async Task ListMembers_OfTheGlobalType_LeavesOutWhatTheCompilerAdded()
    {
        // Asked for by name, the global type keeps the filter: its members are judged on their
        // own, so the static constructor, the runtime's helper, the variable's initializer and the
        // field that points to it are left out.
        var path = GlobalFunctionAssembly.Write();
        try
        {
            Assert.Equal(
                "4 members of internal class <Module>:\n" +
                "3 methods:\n" +
                "  internal static int Native.?A0x1f2e3d4c.Shift(int value)\n" +
                "  public static int Native.Values.Compute(int value)\n" +
                "  public static Gadget Native.Values.Make()\n" +
                "1 field:\n" +
                "  public static int Native.Limit",
                await CallToolText("list_members",
                    new() { ["assembly"] = path, ["type_name"] = "<Module>", ["accessibility"] = "all" }));
        }
        finally
        {
            GlobalFunctionAssembly.TryDelete(path);
        }
    }

    [Fact]
    public async Task TheDisposeOfADestructor_IsWrittenAsTheMethodItIntroduces()
    {
        // C++/CLI writes the Dispose() it makes of a destructor sealed and without the new-slot
        // flag, which by its flags is a sealed override; System.Object has no Dispose(), so by the
        // runtime's rule it introduces its slot, and C# writes such an implementation of
        // IDisposable.Dispose without a modifier.
        var path = GlobalFunctionAssembly.Write();
        try
        {
            Assert.Equal(
                "3 members of public class Native.Gadget : IDisposable:\n" +
                "3 methods:\n" +
                "  public Gadget()\n" +
                "  public void Dispose()\n" +
                "  public int Run()",
                await CallToolText("list_members",
                    new() { ["assembly"] = path, ["type_name"] = "Native.Gadget", ["accessibility"] = "all" }));
            Assert.Equal(
                "// Native.Gadget.Dispose() → void\npublic void Dispose()\n{\n}\n",
                await CallToolText("decompile",
                    new() { ["assembly"] = path, ["type_name"] = "Native.Gadget", ["member_name"] = "Dispose" }));
        }
        finally
        {
            GlobalFunctionAssembly.TryDelete(path);
        }
    }

    [Fact]
    public async Task Analyze_ListsTheFunctionsOnTheGlobalType_AndLeavesOutTheInitializer()
    {
        var path = GlobalFunctionAssembly.Write();
        try
        {
            Assert.Equal(
                "1 user of Native.Gadget:\n<Module>.Native.Values.Make()",
                await CallToolText("analyze",
                    new() { ["assembly"] = path, ["kind"] = "used_by", ["type_name"] = "Native.Gadget" }));
            Assert.Equal(
                "1 symbol used by Native.Gadget.Run() [declared]:\n<Module>.Native.Values.Compute(int)",
                await CallToolText("analyze",
                    new() { ["assembly"] = path, ["kind"] = "uses", ["type_name"] = "Native.Gadget", ["member_name"] = "Run" }));
            // The variable is set only by the initializer the compiler added.
            Assert.Equal(
                "No writers of <Module>.Native.Limit [declared]\n" +
                "Not shown: 1 compiler-generated; include_compiler_generated lists it",
                await CallToolText("analyze", new()
                {
                    ["assembly"] = path, ["kind"] = "assigned_by", ["type_name"] = "<Module>", ["member_name"] = "Native.Limit",
                }));
        }
        finally
        {
            GlobalFunctionAssembly.TryDelete(path);
        }
    }

    [Fact]
    public async Task FindTypes_LeavesOutTheGlobalTypeAndTheHelperTypesOfCppCli()
    {
        var path = GlobalFunctionAssembly.Write();
        try
        {
            Assert.Equal(
                "1 type:\nNative.Gadget",
                await CallToolText("find_types", new() { ["assembly"] = path, ["accessibility"] = "all" }));
            Assert.Equal(
                "4 types:\n<CppImplementationDetails>.$ArrayType$$$BY03K\n<CrtImplementationDetails>.ModuleLoadException\n" +
                "<Module>\nNative.Gadget",
                await CallToolText("find_types",
                    new() { ["assembly"] = path, ["accessibility"] = "all", ["include_compiler_generated"] = true }));
        }
        finally
        {
            GlobalFunctionAssembly.TryDelete(path);
        }
    }

    [Fact]
    public async Task SearchCode_OverTheAssembly_FindsTheLinesOfTheFunctionsOnTheGlobalType()
    {
        var path = GlobalFunctionAssembly.Write();
        try
        {
            Assert.Equal(
                "2 lines matching Shift:\n" +
                "<Module>.Native.?A0x1f2e3d4c.Shift(int)\n  internal static int Native.?A0x1f2e3d4c.Shift(int value)\n" +
                "<Module>.Native.Values.Compute(int)\n  return Native.?A0x1f2e3d4c.Shift(value + 1);",
                await CallToolText("search_code", new() { ["assembly"] = path, ["regex"] = "Shift" }));
        }
        finally
        {
            GlobalFunctionAssembly.TryDelete(path);
        }
    }

    [Fact]
    public async Task Compare_AChangedFunctionOnTheGlobalType_IsAChangeOfThatFunction_NotOfItsCaller()
    {
        // Run calls Compute, whose body alone differs. Compute is no generated code of Run's, so
        // Run is unchanged, and the change stands on the global type.
        var a = GlobalFunctionAssembly.Write(addend: 1);
        var b = GlobalFunctionAssembly.Write(addend: 2);
        try
        {
            Assert.Equal(
                "1 changed type:\n~ <Module> [bodies]",
                await CallToolText("compare", new() { ["assembly_a"] = a, ["assembly_b"] = b }));
            Assert.Equal(
                "1 member change in <Module>:\n~ public static int Native.Values.Compute(int value)",
                await CallToolText("compare",
                    new() { ["assembly_a"] = a, ["assembly_b"] = b, ["type_name"] = "<Module>" }));
        }
        finally
        {
            GlobalFunctionAssembly.TryDelete(a, b);
        }
    }

    [Fact]
    public async Task Compare_WithABuildWhoseGlobalTypeHoldsNoFunction_ComparesTheGlobalTypes()
    {
        // Every module has a global type. The Burst-shaped class stands in for a build whose global
        // type holds nothing the code wrote, as a C# assembly's does: compare pairs it with the other
        // build's, so <Module> shows as changed, not as added.
        var a = BurstShapedAssembly.Write("0000ABCD", BurstShapedAssembly.Returns(1));
        var b = GlobalFunctionAssembly.Write();
        try
        {
            Assert.Equal(
                "3 changed types:\n~ <Module> [members]\n- BurstShaped.Container\n+ Native.Gadget",
                await CallToolText("compare", new() { ["assembly_a"] = a, ["assembly_b"] = b }));
        }
        finally
        {
            GlobalFunctionAssembly.TryDelete(a, b);
        }
    }

    [Fact]
    public async Task ATypeNameThatFindsNoType_NamesTheHelperTypeOfThatName()
    {
        // A helper type of C++/CLI's counts as generated by its namespace, but a caller who wrote its
        // own name under another namespace is told of it.
        var path = GlobalFunctionAssembly.Write();
        try
        {
            Assert.Equal(
                "Error: ArgumentException: Type not found: Wrong.ModuleLoadException. " +
                "Types named ModuleLoadException: <CrtImplementationDetails>.ModuleLoadException.",
                await CallToolError("list_members", new() { ["assembly"] = path, ["type_name"] = "Wrong.ModuleLoadException" }));

            // Its own name alone means it, as the name of any type that one type bears.
            CallToolResult result = await _server.Client.CallToolAsync("list_members",
                new Dictionary<string, object?> { ["assembly"] = path, ["type_name"] = "ModuleLoadException" });
            string text = string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));
            Assert.True(result.IsError != true, $"Expected an answer, got: {text}");
            Assert.StartsWith("No members of internal class <CrtImplementationDetails>.ModuleLoadException", text);
        }
        finally
        {
            GlobalFunctionAssembly.TryDelete(path);
        }
    }

    private Task<string> CallToolText(string toolName, Dictionary<string, object?> arguments) =>
        CallToolText(_server.Client, toolName, arguments);

    /// <summary>Calls an ILens MCP tool, fails the test unless it returned an error, and returns its text.</summary>
    private async Task<string> CallToolError(string toolName, Dictionary<string, object?> arguments)
    {
        CallToolResult result = await _server.Client.CallToolAsync(toolName, arguments);
        string text = string.Join(
            "\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));
        Assert.True(result.IsError == true, $"Tool '{toolName}' did not return an error: {text}");
        return text;
    }

    /// <summary>
    /// Calls an ILens MCP tool, fails the test if it returned an error, and returns the
    /// concatenated text content.
    /// </summary>
    private static async Task<string> CallToolText(
        McpClient client, string toolName, Dictionary<string, object?> arguments)
    {
        CallToolResult result = await client.CallToolAsync(toolName, arguments);
        string text = string.Join(
            "\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));
        Assert.True(result.IsError != true, $"Tool '{toolName}' returned an error: {text}");
        return text;
    }
}
