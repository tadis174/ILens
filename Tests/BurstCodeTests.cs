using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Tests;

/// <summary>
/// End-to-end tests for the copy of a method's code Unity's Burst compiler keeps,
/// <c>X$BurstManaged</c>, beside the method X it turns into a call to its wrapper: the copy counts
/// as compiler-generated and as one of X's parts, so the questions of who uses what report its
/// code under X, the questions that show code name the copy, which the decompiler writes as a
/// member of its own, and decompile shows the copy's code after X. BurstShapedAssembly writes the
/// class, whose copy calls the class's Helper.
/// </summary>
public sealed class BurstCodeTests : IClassFixture<ILensServerFixture>
{
    private readonly ILensServerFixture _server;

    public BurstCodeTests(ILensServerFixture server) => _server = server;

    [Fact]
    public async Task ListMembersAndFindMethods_LeaveOutTheCopyBurstKeeps()
    {
        var path = BurstShapedAssembly.Write("0000ABCD", BurstShapedAssembly.CallsHelper(3));
        try
        {
            Assert.Equal(
                "2 members of public static class BurstShaped.Container:\n2 methods:\n" +
                "  public static int Compute()\n  public static int Helper(int value)",
                await CallToolText("list_members", new() { ["assembly"] = path, ["type_name"] = "BurstShaped.Container" }));
            Assert.Equal(
                "2 methods:\nstatic BurstShaped.Container.Compute() → int\nstatic BurstShaped.Container.Helper(int) → int",
                await CallToolText("find_methods", new() { ["assembly"] = path }));
            Assert.Contains("public static int Compute$BurstManaged()",
                await CallToolText("list_members",
                    new() { ["assembly"] = path, ["type_name"] = "BurstShaped.Container", ["include_compiler_generated"] = true }));
        }
        finally
        {
            BurstShapedAssembly.TryDelete(path);
        }
    }

    [Fact]
    public async Task Analyze_ReportsWhatTheCopyDoes_UnderTheMethodBurstCompiles()
    {
        var path = BurstShapedAssembly.Write("0000ABCD", BurstShapedAssembly.CallsHelper(3));
        try
        {
            Assert.Equal(
                "1 user of BurstShaped.Container.Helper(int) [declared]:\nBurstShaped.Container.Compute()",
                await CallToolText("analyze", new()
                {
                    ["assembly"] = path, ["kind"] = "used_by", ["type_name"] = "BurstShaped.Container", ["member_name"] = "Helper",
                }));
            Assert.Equal(
                "1 symbol used by BurstShaped.Container.Compute() [declared]:\nBurstShaped.Container.Helper(int)",
                await CallToolText("analyze", new()
                {
                    ["assembly"] = path, ["kind"] = "uses", ["type_name"] = "BurstShaped.Container", ["member_name"] = "Compute",
                }));
        }
        finally
        {
            BurstShapedAssembly.TryDelete(path);
        }
    }

    [Fact]
    public async Task CallSitesAndSearchCode_NameTheCopy_WhichTheDecompilerWritesApart()
    {
        // The code the decompiler writes for Compute is the call to Burst's wrapper, so the
        // answers that show code show the call in the copy, under the copy's name.
        var path = BurstShapedAssembly.Write("0000ABCD", BurstShapedAssembly.CallsHelper(3));
        try
        {
            Assert.Equal(
                "1 call to BurstShaped.Container.Helper(int):\nBurstShaped.Container.Compute$BurstManaged()\n  Helper(3)",
                await CallToolText("analyze", new()
                {
                    ["assembly"] = path, ["kind"] = "call_sites", ["type_name"] = "BurstShaped.Container", ["member_name"] = "Helper",
                }));
            Assert.Equal(
                "1 line matching Helper\\(3:\nBurstShaped.Container.Compute$BurstManaged()\n  return Helper(3);",
                await CallToolText("search_code", new() { ["assembly"] = path, ["regex"] = "Helper\\(3" }));
        }
        finally
        {
            BurstShapedAssembly.TryDelete(path);
        }
    }

    [Fact]
    public async Task Decompile_OfAMethodBurstCompiles_ShowsTheCopyAfterIt()
    {
        var path = BurstShapedAssembly.Write("0000ABCD", BurstShapedAssembly.CallsHelper(3));
        try
        {
            Assert.Equal(
                "// BurstShaped.Container.Compute() → int\n" +
                "public static int Compute()\n{\n\treturn Compute_0000ABCD$BurstDirectCall.Invoke();\n}\n\n" +
                "// Generated: BurstShaped.Container.Compute$BurstManaged()\n" +
                "public static int Compute$BurstManaged()\n{\n\treturn Helper(3);\n}\n",
                await CallToolText("decompile",
                    new() { ["assembly"] = path, ["type_name"] = "BurstShaped.Container", ["member_name"] = "Compute" }));
        }
        finally
        {
            BurstShapedAssembly.TryDelete(path);
        }
    }

    [Fact]
    public async Task Uses_OfAMethodOfBurstsWrapper_ListsWhatThatMethodCalls()
    {
        // The wrapper's Invoke calls the copy, whose code is Compute's and not Invoke's.
        var path = BurstShapedAssembly.Write("0000ABCD", BurstShapedAssembly.CallsHelper(3));
        try
        {
            Assert.Equal(
                "1 symbol used by BurstShaped.Container.Compute_0000ABCD$BurstDirectCall.Invoke() [declared]:\n" +
                "BurstShaped.Container.Compute$BurstManaged()",
                await CallToolText("analyze", new()
                {
                    ["assembly"] = path, ["kind"] = "uses", ["type_name"] = "BurstShaped.Container.Compute_0000ABCD$BurstDirectCall",
                    ["member_name"] = "Invoke",
                }));
        }
        finally
        {
            BurstShapedAssembly.TryDelete(path);
        }
    }

    private Task<string> CallToolText(string toolName, Dictionary<string, object?> arguments) =>
        CallToolText(_server.Client, toolName, arguments);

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
