using ModelContextProtocol.Protocol;

namespace Tests;

/// <summary>
/// End-to-end tests for the declaration lines list_members and compare write: extern on a member
/// whose code lies outside the assembly by its own flags, a platform invoke, an internal call or
/// native code, and none on a delegate's methods, whose code the runtime supplies, or on a method
/// whose body a tool removed; and a parameter without a name written as its type alone.
/// </summary>
public sealed class DeclarationFormTests : IClassFixture<ILensServerFixture>
{
    private readonly ILensServerFixture _server;
    private readonly string _baseShiftPath;
    private readonly string _baseShift2Path;

    public DeclarationFormTests(ILensServerFixture server)
    {
        _server = server;
        var directory = Path.GetDirectoryName(server.AssemblyPath)!;
        _baseShiftPath = Path.Combine(directory, "BaseShift.dll");
        _baseShift2Path = Path.Combine(directory, "BaseShift2.dll");
    }

    // Beep is a DllImport and Count an internal call, as C# declares both extern.
    [Fact]
    public async Task ListMembers_WritesExtern_OnAPlatformInvokeAndAnInternalCall()
    {
        string text = await CallToolText("list_members", new()
        {
            ["assembly"] = _baseShiftPath,
            ["type_name"] = "BaseShift.Bodies.Native",
        });

        Assert.Contains("\n  public static extern bool Beep(uint frequency, uint duration)", text);
        Assert.Contains("\n  public extern int Count()", text);
    }

    // Open is abstract in BaseShift and an internal call in BaseShift2, so both its lines change.
    [Fact]
    public async Task ListMembers_AndCompare_WriteExtern_WhereAnAbstractMethodBecameAnInternalCall()
    {
        string members = await CallToolText("list_members", new()
        {
            ["assembly"] = _baseShift2Path,
            ["type_name"] = "BaseShift.Bodies.Hatch",
        });
        Assert.Contains("\n  public extern void Open()", members);

        string compared = await CallToolText("compare", new()
        {
            ["assembly_a"] = _baseShiftPath,
            ["assembly_b"] = _baseShift2Path,
            ["type_name"] = "BaseShift.Bodies.Hatch",
        });
        Assert.Contains("\n~ public abstract void Open() → public extern void Open()", compared);
    }

    // A property or event is extern where every accessor it has is an internal call, as the
    // decompiler writes it; Level's setter has a body, so Level is not.
    [Fact]
    public async Task ListMembers_WritesExtern_OnAPropertyOrEventWhoseAccessorsAllAreInternalCalls()
    {
        var path = ExternAccessorAssembly.Write();
        try
        {
            string text = await CallToolText("list_members", new()
            {
                ["assembly"] = path,
                ["type_name"] = "Natives.Engine",
            });

            Assert.Contains("\n  public extern bool Enabled { get; set; }", text);
            Assert.Contains("\n  public int Level { get; set; }", text);
            Assert.Contains("\n  public extern event EventHandler Changed", text);
        }
        finally
        {
            ExternAccessorAssembly.TryDelete(path);
        }
    }

    // The runtime supplies a delegate's methods, which C# never declares: no extern.
    [Fact]
    public async Task ListMembers_WritesNoExtern_OnADelegatesMethods()
    {
        string text = await CallToolText("list_members", new()
        {
            ["assembly"] = _baseShiftPath,
            ["type_name"] = "BaseShift.Variance.Mapping<,>",
        });

        Assert.DoesNotContain("extern", text);
        Assert.Contains("Invoke(", text);
    }

    // A copy whose bodies a tool removed keeps each method's flags, which say nothing of code
    // outside the assembly, so no method of it is extern.
    [Fact]
    public async Task ListMembers_WritesNoExtern_OnAMethodWhoseBodyAToolRemoved()
    {
        var path = CodelessAssembly.Write(CodelessAssembly.Kind.Stripped, second: false);
        try
        {
            string text = await CallToolText("list_members", new()
            {
                ["assembly"] = path,
                ["type_name"] = "Plates.Stack",
            });

            Assert.DoesNotContain("extern", text);
            Assert.Contains("\n  public int Count()", text);
        }
        finally
        {
            CodelessAssembly.TryDelete(path);
        }
    }

    // The compiler gives the struct its local function captures no parameter name, so the line
    // writes the parameter's type alone, with no space before the bracket.
    [Fact]
    public async Task ListMembers_AndCompare_WriteAParameterWithoutAName_AsItsTypeAlone()
    {
        string members = await CallToolText("list_members", new()
        {
            ["assembly"] = _baseShiftPath,
            ["type_name"] = "BaseShift.Generated.Renumbered",
            ["name_contains"] = "AddSeed",
            ["include_compiler_generated"] = true,
            ["accessibility"] = "all",
        });
        Assert.EndsWith("\n  internal static int <LocalFunctionCapturing>g__AddSeed|5_0(int x, ref <>c__DisplayClass5_0)", members);

        string compared = await CallToolText("compare", new()
        {
            ["assembly_a"] = _baseShiftPath,
            ["assembly_b"] = _baseShift2Path,
            ["type_name"] = "BaseShift.Generated.Renumbered",
            ["include_compiler_generated"] = true,
        });
        Assert.Contains("\n- internal static int <LocalFunctionCapturing>g__AddSeed|5_0(int x, ref <>c__DisplayClass5_0)\n", compared);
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
