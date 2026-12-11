using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Tests;

/// <summary>
/// End-to-end tests for questions that read code, asked of a reference assembly. Such an assembly
/// carries ReferenceAssemblyAttribute and holds a library's declarations without their code, so
/// analyze's kinds that read code, search_code, find_harmony_dependencies and decompile refuse it
/// rather than answer from its placeholders, which would say that nothing uses, calls or creates a
/// member, or read as a member's code. The kinds that read declarations alone, and list_members,
/// find_methods and find_types, answer as for any assembly and then say that such an assembly can
/// leave out what lies outside the public API. The build of Plates that
/// <see cref="CodelessAssembly"/> writes with the mark has bodies that hold code, so the mark alone
/// decides, and the build without it is the control.
/// </summary>
public sealed class ReferenceAssemblyTests : IClassFixture<ILensServerFixture>
{
    private const string Stack = "Plates.Stack";

    private const string Refusal =
        "This assembly is a reference assembly, which holds a library's declarations without their code, so ";

    private const string LeftOut =
        "Not checked: what lies outside the public API, which a reference assembly can leave out; " +
        "ask the build the library runs as";

    private readonly ILensServerFixture _server;

    public ReferenceAssemblyTests(ILensServerFixture server) => _server = server;

    // A type of another assembly and a name the assembly does not have are refused alike, since
    // no name of a reference assembly can be answered from code.
    [Theory]
    [InlineData(Stack, "Count", "used_by")]
    [InlineData(Stack, "Count", "call_sites")]
    [InlineData(Stack, "Count", "uses")]
    [InlineData(Stack, null, "used_by")]
    [InlineData(Stack, null, "instantiated_by")]
    [InlineData(Stack, "Size", "read_by")]
    [InlineData(Stack, "Size", "assigned_by")]
    [InlineData("System.Object", null, "used_by")]
    [InlineData(Stack, "Missing", "used_by")]
    public async Task Analyze_AKindThatReadsCode_OnAReferenceAssembly_IsRefused(
        string typeName, string? memberName, string kind)
    {
        var path = CodelessAssembly.Write(CodelessAssembly.Kind.Marked, second: false);
        try
        {
            Assert.Equal(
                Refusal + $"'{kind}' cannot be answered from it; ask the build the library runs as. exposed_by, " +
                "extension_methods, applied_to, overridden_by, implemented_by and implements read declarations " +
                "alone and answer here.",
                await CallToolError("analyze", Analyze(path, typeName, memberName, kind)));
        }
        finally
        {
            CodelessAssembly.TryDelete(path);
        }
    }

    // A type of another assembly is answered from the assembly's references, which a reference
    // assembly can lack as well.
    [Theory]
    [InlineData(Stack, null, "exposed_by")]
    [InlineData(Stack, null, "extension_methods")]
    [InlineData(Stack, "Count", "overridden_by")]
    [InlineData(Stack, "Count", "implements")]
    [InlineData("System.IDisposable", null, "implemented_by")]
    [InlineData("System.Object", null, "exposed_by")]
    public async Task Analyze_AKindThatReadsDeclarations_OnAReferenceAssembly_AnswersAsWithoutTheMark_ThenSaysWhatItCanLeaveOut(
        string typeName, string? memberName, string kind)
    {
        var marked = CodelessAssembly.Write(CodelessAssembly.Kind.Marked, second: false);
        var code = CodelessAssembly.Write(CodelessAssembly.Kind.Code, second: false);
        try
        {
            var unmarked = await CallToolText("analyze", Analyze(code, typeName, memberName, kind));
            Assert.DoesNotContain("Not checked", unmarked);
            Assert.Equal(unmarked + "\n" + LeftOut,
                await CallToolText("analyze", Analyze(marked, typeName, memberName, kind)));
        }
        finally
        {
            CodelessAssembly.TryDelete(marked, code);
        }
    }

    // A compiler's reference assembly leaves out private members, and a reference pack internal
    // types and members as well, so a list of declarations says what it cannot show, whatever
    // accessibility it was asked with: a reference pack also leaves out the public members of the
    // types it leaves out.
    [Theory]
    [InlineData("list_members", null)]
    [InlineData("list_members", "all")]
    [InlineData("find_methods", null)]
    [InlineData("find_methods", "all")]
    [InlineData("find_types", null)]
    [InlineData("find_types", "public")]
    public async Task ListingDeclarations_OnAReferenceAssembly_AnswersAsWithoutTheMark_ThenSaysWhatItCanLeaveOut(
        string tool, string? accessibility)
    {
        var marked = CodelessAssembly.Write(CodelessAssembly.Kind.Marked, second: false);
        var code = CodelessAssembly.Write(CodelessAssembly.Kind.Code, second: false);
        try
        {
            var unmarked = await CallToolText(tool, Listing(code));
            Assert.DoesNotContain("Not checked", unmarked);
            Assert.Equal(unmarked + "\n" + LeftOut, await CallToolText(tool, Listing(marked)));
        }
        finally
        {
            CodelessAssembly.TryDelete(marked, code);
        }

        Dictionary<string, object?> Listing(string path)
        {
            var arguments = new Dictionary<string, object?> { ["assembly"] = path };
            if (tool == "list_members")
                arguments["type_name"] = Stack;
            if (accessibility is not null)
                arguments["accessibility"] = accessibility;
            return arguments;
        }
    }

    // A name the assembly does not have reads alike whether it was misspelled or left out, so an
    // error that says a type, a namespace or a member was not found says what such an assembly can
    // leave out; compare says it of each build that is one.
    [Theory]
    [InlineData("list_members")]
    [InlineData("find_methods")]
    [InlineData("find_types")]
    [InlineData("analyze")]
    [InlineData("compare")]
    public async Task NotFound_OnAReferenceAssembly_SaysWhatItCanLeaveOut(string tool)
    {
        var marked = CodelessAssembly.Write(CodelessAssembly.Kind.Marked, second: false);
        var code = CodelessAssembly.Write(CodelessAssembly.Kind.Code, second: false);
        try
        {
            var unmarked = await CallToolError(tool, Question(code));
            Assert.DoesNotContain("reference assembly", unmarked);
            var subject = tool == "compare" ? "A is a reference assembly" : "This assembly is a reference assembly";
            Assert.Equal(
                $"{unmarked} {subject}, which can leave out what lies outside the public API; " +
                "ask the build the library runs as.",
                await CallToolError(tool, Question(marked)));
        }
        finally
        {
            CodelessAssembly.TryDelete(marked, code);
        }

        Dictionary<string, object?> Question(string path) => tool switch
        {
            "find_types" => new() { ["assembly"] = path, ["namespace"] = "Plates.Missing" },
            "analyze" => Analyze(path, Stack, "Missing", "overridden_by"),
            "compare" => new() { ["assembly_a"] = path, ["assembly_b"] = code, ["type_name"] = "Plates.Missing" },
            _ => new() { ["assembly"] = path, ["type_name"] = "Plates.Missing" },
        };
    }

    // The mark itself is a declaration, which applied_to finds on the assembly.
    [Fact]
    public async Task Analyze_AppliedTo_OnAReferenceAssembly_NamesTheAssemblyMarked()
    {
        var path = CodelessAssembly.Write(CodelessAssembly.Kind.Marked, second: false);
        try
        {
            Assert.Equal(
                "1 symbol marked with System.Runtime.CompilerServices.ReferenceAssemblyAttribute:\nassembly Plates\n" +
                LeftOut,
                await CallToolText("analyze",
                    Analyze(path, "System.Runtime.CompilerServices.ReferenceAssemblyAttribute", null, "applied_to")));
        }
        finally
        {
            CodelessAssembly.TryDelete(path);
        }
    }

    [Fact]
    public async Task SearchCode_OnAReferenceAssembly_IsRefused()
    {
        var path = CodelessAssembly.Write(CodelessAssembly.Kind.Marked, second: false);
        try
        {
            Assert.Equal(
                Refusal + "there is no code to search; ask the build the library runs as. find_methods and " +
                "list_members read declarations alone and answer here.",
                await CallToolError("search_code", new() { ["assembly"] = path, ["regex"] = "Size" }));
        }
        finally
        {
            CodelessAssembly.TryDelete(path);
        }
    }

    [Fact]
    public async Task FindHarmonyDependencies_OnAReferenceAssembly_IsRefused()
    {
        var path = CodelessAssembly.Write(CodelessAssembly.Kind.Marked, second: false);
        try
        {
            Assert.Equal(
                Refusal + "the patches it applies and the members it looks up cannot be read from it; ask the " +
                "build the mod runs as.",
                await CallToolError("find_harmony_dependencies", new() { ["assembly"] = path }));
        }
        finally
        {
            CodelessAssembly.TryDelete(path);
        }
    }

    // A whole type, a member, a type of another assembly, an array type and a name the assembly
    // does not have are refused alike, since no name of a reference assembly has code to show. The
    // second build has the property Top.
    [Theory]
    [InlineData(Stack, null, false)]
    [InlineData(Stack, "Count", false)]
    [InlineData(Stack, "Size", false)]
    [InlineData(Stack, "Top", true)]
    [InlineData(Stack, "get_Top", true)]
    [InlineData("System.Object", null, false)]
    [InlineData("Plates.Stack[]", "Count", false)]
    [InlineData(Stack, "Missing", false)]
    public async Task Decompile_OnAReferenceAssembly_IsRefused(string typeName, string? memberName, bool second)
    {
        var path = CodelessAssembly.Write(CodelessAssembly.Kind.Marked, second);
        try
        {
            Assert.Equal(
                Refusal + "there is no code to decompile; ask the build the library runs as. find_methods and " +
                "list_members read declarations alone and answer here.",
                await CallToolError("decompile", Decompile(path, typeName, memberName)));
        }
        finally
        {
            CodelessAssembly.TryDelete(path);
        }
    }

    // Without the mark, the same code answers: Stack's constructor sets Size, and Count returns 1.
    [Fact]
    public async Task Analyze_SearchCode_AndDecompile_WithoutTheMark_ReadTheCode()
    {
        var path = CodelessAssembly.Write(CodelessAssembly.Kind.Code, second: false);
        try
        {
            Assert.Equal("1 writer of Plates.Stack.Size [declared]:\nPlates.Stack..ctor()",
                await CallToolText("analyze", Analyze(path, Stack, "Size", "assigned_by")));
            Assert.Contains("  Size = 1;",
                (await CallToolText("search_code", new() { ["assembly"] = path, ["regex"] = "Size = 1" })).Split('\n'));
            Assert.Contains("return 1;", await CallToolText("decompile", Decompile(path, Stack, "Count")));
        }
        finally
        {
            CodelessAssembly.TryDelete(path);
        }
    }

    private static Dictionary<string, object?> Decompile(string path, string typeName, string? memberName)
    {
        var arguments = new Dictionary<string, object?> { ["assembly"] = path, ["type_name"] = typeName };
        if (memberName is not null)
            arguments["member_name"] = memberName;
        return arguments;
    }

    private static Dictionary<string, object?> Analyze(string path, string typeName, string? memberName, string kind)
    {
        var arguments = new Dictionary<string, object?> { ["assembly"] = path, ["type_name"] = typeName, ["kind"] = kind };
        if (memberName is not null)
            arguments["member_name"] = memberName;
        return arguments;
    }

    /// <summary>
    /// Calls an ILens MCP tool, fails the test if it returned an error, and returns the
    /// concatenated text content.
    /// </summary>
    private async Task<string> CallToolText(string toolName, Dictionary<string, object?> arguments)
    {
        CallToolResult result = await _server.Client.CallToolAsync(toolName, arguments);
        string text = string.Join(
            "\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));
        Assert.True(result.IsError != true, $"Tool '{toolName}' returned an error: {text}");
        return text;
    }

    /// <summary>
    /// Calls an ILens MCP tool, fails the test unless it returned an error, and returns the error's
    /// message without the prefix the error filter puts before it.
    /// </summary>
    private async Task<string> CallToolError(string toolName, Dictionary<string, object?> arguments)
    {
        CallToolResult result = await _server.Client.CallToolAsync(toolName, arguments);
        string text = string.Join(
            "\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));
        Assert.True(result.IsError, $"Expected an error from '{toolName}', got: {text}");
        const string prefix = "Error: ArgumentException: ";
        Assert.StartsWith(prefix, text);
        return text[prefix.Length..];
    }
}
