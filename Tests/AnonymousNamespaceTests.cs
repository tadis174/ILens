using ModelContextProtocol.Protocol;

namespace Tests;

/// <summary>
/// End-to-end tests for comparing two builds of a C++/CLI library whose functions in anonymous
/// namespaces carry another code in each build, which <see cref="AnonymousNamespaceAssembly"/>
/// writes: build A names its two namespaces ?A0x11111111 and ?A0x22222222, build B the same
/// namespaces ?A0x33333333 and ?A0x44444444. The comparison pairs the codes by the functions each
/// namespace holds, so the functions match and a call that names one reads alike, while a call
/// that moved to the other namespace's function of the same name is a change.
/// </summary>
public sealed class AnonymousNamespaceTests : IClassFixture<ILensServerFixture>
{
    private readonly ILensServerFixture _server;

    public AnonymousNamespaceTests(ILensServerFixture server)
    {
        _server = server;
    }

    [Fact]
    public async Task Compare_TwoBuildsWhoseAnonymousNamespacesHaveOtherCodes_FindsNoChange()
    {
        var a = AnonymousNamespaceAssembly.Write("11111111", "22222222");
        var b = AnonymousNamespaceAssembly.Write("33333333", "44444444");
        try
        {
            Assert.Equal("No changed types",
                await CallToolText("compare", new() { ["assembly_a"] = a, ["assembly_b"] = b }));
            Assert.Equal("No member changes in <Module>",
                await CallToolText("compare", new() { ["assembly_a"] = a, ["assembly_b"] = b, ["type_name"] = "<Module>" }));
        }
        finally
        {
            AnonymousNamespaceAssembly.TryDelete(a, b);
        }
    }

    // Compute calls the second namespace's Shift in A and the first's in B. Both namespaces
    // declare Shift, so a placeholder for the code would read the two calls alike.
    [Fact]
    public async Task Compare_ACallThatMovedToTheOtherNamespacesFunctionOfTheSameName_IsAChange()
    {
        var a = AnonymousNamespaceAssembly.Write("11111111", "22222222");
        var b = AnonymousNamespaceAssembly.Write("33333333", "44444444", shiftInFirst: true);
        try
        {
            Assert.Equal("1 member change in <Module>:\n~ public static int Native.Compute(int value)",
                await CallToolText("compare", new() { ["assembly_a"] = a, ["assembly_b"] = b, ["type_name"] = "<Module>" }));
            var diff = await CallToolText("compare", new()
            {
                ["assembly_a"] = a,
                ["assembly_b"] = b,
                ["type_name"] = "<Module>",
                ["member_name"] = "Native.Compute",
                ["format"] = "il",
            });
            Assert.Contains("\n-IL_0001: call int32 '<Module>'::Native.?A0x#2.Shift(int32)\n", diff);
            Assert.Contains("\n+IL_0001: call int32 '<Module>'::Native.?A0x#1.Shift(int32)\n", diff);
        }
        finally
        {
            AnonymousNamespaceAssembly.TryDelete(a, b);
        }
    }

    // Tag returns a text that holds a code in each build. A string literal is no name, so its
    // text is compared as it stands.
    [Fact]
    public async Task Compare_ACodeInAStringLiteral_IsComparedAsWritten()
    {
        var a = AnonymousNamespaceAssembly.Write("11111111", "22222222", tag: "?A0x11111111");
        var b = AnonymousNamespaceAssembly.Write("33333333", "44444444", tag: "?A0x33333333");
        try
        {
            Assert.Equal("1 member change in <Module>:\n~ public static string Native.Tag()",
                await CallToolText("compare", new() { ["assembly_a"] = a, ["assembly_b"] = b, ["type_name"] = "<Module>" }));
        }
        finally
        {
            AnonymousNamespaceAssembly.TryDelete(a, b);
        }
    }

    // A function of an anonymous namespace can be asked about by the name either build gives it,
    // and by the label a diff writes for its namespace's code.
    [Theory]
    [InlineData("Native.?A0x11111111.Scale")]
    [InlineData("Native.?A0x33333333.Scale")]
    [InlineData("Native.?A0x#1.Scale")]
    public async Task Compare_AFunctionOfAnAnonymousNamespace_IsFoundByEitherBuildsName(string memberName)
    {
        var a = AnonymousNamespaceAssembly.Write("11111111", "22222222");
        var b = AnonymousNamespaceAssembly.Write("33333333", "44444444");
        try
        {
            Assert.Equal("// <Module>.Native.?A0x11111111.Scale(int) → int — bodies are identical in both assemblies.",
                await CallToolText("compare", new()
                {
                    ["assembly_a"] = a,
                    ["assembly_b"] = b,
                    ["type_name"] = "<Module>",
                    ["member_name"] = memberName,
                }));
        }
        finally
        {
            AnonymousNamespaceAssembly.TryDelete(a, b);
        }
    }

    private async Task<string> CallToolText(string toolName, Dictionary<string, object?> arguments)
    {
        CallToolResult result = await _server.Client.CallToolAsync(toolName, arguments);
        string text = string.Join(
            "\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));
        Assert.True(result.IsError != true, $"Tool '{toolName}' returned an error: {text}");
        return text;
    }
}
