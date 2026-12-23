using ModelContextProtocol.Protocol;

namespace Tests;

/// <summary>
/// End-to-end tests for a member the decompiler cannot decompile, an async method of the copy of
/// the SearchText fixture that <see cref="NativeEntryPointAssembly"/> writes. The decompiler
/// writes a report of about forty lines into such a member, a request to report the error and its
/// stack trace, whose frames can differ between two runs of one build; every answer that shows
/// the code carries one line in its place, with the error's type and message.
/// </summary>
public sealed class DecompileFailureTests : IClassFixture<ILensServerFixture>
{
    private const string Line =
        "// ILSpy could not decompile this member: System.BadImageFormatException: Read out of bounds.";

    private readonly ILensServerFixture _server;

    public DecompileFailureTests(ILensServerFixture server)
    {
        _server = server;
    }

    [Fact]
    public async Task Decompile_ShortensTheReportOfAMemberTheDecompilerCannotDecompile()
    {
        var path = NativeEntryPointAssembly.Write();
        try
        {
            Assert.Equal(
                "// SearchText.Shapes.InAsyncMethod() → Task\n" +
                "using System.Diagnostics;\n" +
                "using System.Runtime.CompilerServices;\n" +
                "using System.Threading.Tasks;\n" +
                "\n" +
                "[AsyncStateMachine(typeof(<InAsyncMethod>d__4))]\n" +
                "[DebuggerStepThrough]\n" +
                "public Task InAsyncMethod()\n" +
                "{\n" +
                "\t" + Line + "\n" +
                "}\n",
                await CallToolText("decompile", new()
                {
                    ["assembly"] = path,
                    ["type_name"] = "SearchText.Shapes",
                    ["member_name"] = "InAsyncMethod",
                }));
        }
        finally
        {
            NativeEntryPointAssembly.TryDelete(path);
        }
    }

    // The whole type carries the line in the member's body, and none of the report.
    [Fact]
    public async Task DecompileOfTheType_CarriesTheLineAlone()
    {
        var path = NativeEntryPointAssembly.Write();
        try
        {
            string text = await CallToolText("decompile", new()
            {
                ["assembly"] = path,
                ["type_name"] = "SearchText.Shapes",
            });

            Assert.Contains("\t\t" + Line + "\n", text);
            Assert.DoesNotContain("Please report", text);
            Assert.DoesNotContain(" at ", text);
        }
        finally
        {
            NativeEntryPointAssembly.TryDelete(path);
        }
    }

    // search_code reads the code as decompile writes it, so a pattern that the report's lines
    // would match finds the one line. The search keeps to the type, since another async method
    // in the fixture would fail as well.
    [Fact]
    public async Task SearchCode_FindsTheLineAlone()
    {
        var path = NativeEntryPointAssembly.Write();
        try
        {
            Assert.Equal(
                "1 line matching ILSpy|report| at  in SearchText.Shapes:\n" +
                "SearchText.Shapes.InAsyncMethod()\n" +
                "  " + Line,
                await CallToolText("search_code", new()
                {
                    ["assembly"] = path,
                    ["type_name"] = "SearchText.Shapes",
                    ["regex"] = "ILSpy|report| at ",
                }));
        }
        finally
        {
            NativeEntryPointAssembly.TryDelete(path);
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
