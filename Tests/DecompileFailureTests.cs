using ModelContextProtocol.Protocol;

namespace Tests;

/// <summary>
/// End-to-end tests for a member the decompiler cannot decompile, which
/// <see cref="SetterDelegateAssembly"/> writes. The decompiler writes a report of about forty
/// lines into such a member, a request to report the error and its stack trace, whose frames can
/// differ between two runs of one build; every answer that shows the code carries one line in its
/// place, with the error's type and message.
/// </summary>
public sealed class DecompileFailureTests : IClassFixture<ILensServerFixture>
{
    private const string Line =
        "// ILSpy could not decompile this member: System.ArgumentNullException: Value cannot be null. (Parameter 'source')";

    private readonly ILensServerFixture _server;

    public DecompileFailureTests(ILensServerFixture server)
    {
        _server = server;
    }

    [Fact]
    public async Task Decompile_ShortensTheReportOfAMemberTheDecompilerCannotDecompile()
    {
        var path = SetterDelegateAssembly.Write();
        try
        {
            Assert.Equal(
                "// SetterDelegate.Shapes.FromSetter() → Action<int>\n" +
                "using System;\n" +
                "\n" +
                "public Action<int> FromSetter()\n" +
                "{\n" +
                "\t" + Line + "\n" +
                "}\n",
                await CallToolText("decompile", new()
                {
                    ["assembly"] = path,
                    ["type_name"] = "SetterDelegate.Shapes",
                    ["member_name"] = "FromSetter",
                }));
        }
        finally
        {
            SetterDelegateAssembly.TryDelete(path);
        }
    }

    // The whole type carries the line in the member's body, and none of the report.
    [Fact]
    public async Task DecompileOfTheType_CarriesTheLineAlone()
    {
        var path = SetterDelegateAssembly.Write();
        try
        {
            string text = await CallToolText("decompile", new()
            {
                ["assembly"] = path,
                ["type_name"] = "SetterDelegate.Shapes",
            });

            Assert.Contains("\t\t" + Line + "\n", text);
            Assert.DoesNotContain("Please report", text);
            Assert.DoesNotContain(" at ", text);
        }
        finally
        {
            SetterDelegateAssembly.TryDelete(path);
        }
    }

    // search_code reads the code as decompile writes it, so a pattern that the report's lines
    // would match finds the one line.
    [Fact]
    public async Task SearchCode_FindsTheLineAlone()
    {
        var path = SetterDelegateAssembly.Write();
        try
        {
            Assert.Equal(
                "1 line matching ILSpy|report| at :\n" +
                "SetterDelegate.Shapes.FromSetter()\n" +
                "  " + Line,
                await CallToolText("search_code", new()
                {
                    ["assembly"] = path,
                    ["regex"] = "ILSpy|report| at ",
                }));
        }
        finally
        {
            SetterDelegateAssembly.TryDelete(path);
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
