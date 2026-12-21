using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Tests;

/// <summary>
/// End-to-end tests for the members of F# classes that introduce a slot and their overrides. The
/// F# compiler writes no member with the new-slot flag, which the C# compiler sets on every member
/// that introduces its slot, so by its flags such a member reads as an override that overrides
/// nothing. FSharpOverrides holds a class's abstract members with a default and one without, their
/// overrides in a class and in an object expression, whose property F# writes as a method without
/// a property row, or two for a property with a getter and a setter, overrides of System.Object's
/// and System.Exception's members, which another assembly defines, and calls through each. FSharpCode holds the struct F# makes of a task
/// expression, whose interface members read as overrides by their flags.
/// </summary>
public sealed class FSharpOverrideTests : IClassFixture<ILensServerFixture>
{
    private readonly ILensServerFixture _server;
    private readonly string _overridesPath;
    private readonly string _fsharpCodePath;

    public FSharpOverrideTests(ILensServerFixture server)
    {
        _server = server;
        var directory = Path.GetDirectoryName(_server.AssemblyPath)!;
        _overridesPath = Path.Combine(directory, "FSharpOverrides.dll");
        _fsharpCodePath = Path.Combine(directory, "FSharpCode.dll");
        foreach (var path in new[] { _overridesPath, _fsharpCodePath })
        {
            if (!File.Exists(path))
                throw new FileNotFoundException(
                    $"Fixture not found: {path}. Tests/Fixtures/ is expected to land here via Tests.csproj's " +
                    "ProjectReference.");
        }
    }

    [Fact]
    public async Task ListMembers_WriteAnFSharpSlotAsVirtualOrAbstract_AndItsOverridesAsOverride()
    {
        Assert.Equal(
            "3 members of public class FSharpOverrides.Shape:\n" +
            "2 methods:\n" +
            "  public Shape()\n" +
            "  public virtual int Scale(int factor)\n" +
            "1 property:\n" +
            "  public virtual int Area { get; }",
            await ListMembers("FSharpOverrides.Shape"));
        Assert.Equal(
            "2 members of public abstract class FSharpOverrides.Plain:\n" +
            "1 method:\n" +
            "  public Plain()\n" +
            "1 property:\n" +
            "  public abstract int Value { get; }",
            await ListMembers("FSharpOverrides.Plain"));

        // The overrides of the slots this assembly introduces, and of members System.Object and
        // System.Exception introduce in another assembly.
        Assert.Equal(
            "4 members of public class FSharpOverrides.Square : Shape:\n" +
            "3 methods:\n" +
            "  public Square()\n" +
            "  public override int Scale(int factor)\n" +
            "  public override string ToString()\n" +
            "1 property:\n" +
            "  public override int Area { get; }",
            await ListMembers("FSharpOverrides.Square"));
        Assert.Equal(
            "2 members of public class FSharpOverrides.Fault : Exception:\n" +
            "1 method:\n" +
            "  public Fault()\n" +
            "1 property:\n" +
            "  public override string Message { get; }",
            await ListMembers("FSharpOverrides.Fault"));
    }

    [Fact]
    public async Task ListMembers_WriteTheInterfaceMembersOfAnFSharpStructWithoutOverride()
    {
        Assert.Equal(
            "9 members of internal struct FSharpCode.Shapes.viaTask@57 : IAsyncStateMachine, IResumableStateMachine<TaskStateMachineData<int>>:\n" +
            "5 methods:\n" +
            "  public void MoveNext()\n" +
            "  public void SetStateMachine(IAsyncStateMachine state)\n" +
            "  public TaskStateMachineData<int> get_Data()\n" +
            "  public int get_ResumptionPoint()\n" +
            "  public void set_Data(TaskStateMachineData<int> value)\n" +
            "4 fields:\n" +
            "  public TaskStateMachineData<int> Data\n" +
            "  public int ResumptionPoint\n" +
            "  public TaskAwaiter awaiter\n" +
            "  public int n",
            await CallToolText("list_members", new()
            {
                ["assembly"] = _fsharpCodePath,
                ["type_name"] = "FSharpCode.Shapes.viaTask@57",
                ["include_compiler_generated"] = true,
                ["accessibility"] = "all",
            }));
    }

    [Fact]
    public async Task Decompile_WritesAnFSharpSlotAsCSharpDoes()
    {
        Assert.Equal(
            "using System;\n" +
            "using Microsoft.FSharp.Core;\n" +
            "\n" +
            "namespace FSharpOverrides;\n" +
            "\n" +
            "[Serializable]\n" +
            "[CompilationMapping(SourceConstructFlags.ObjectType)]\n" +
            "public class Shape\n" +
            "{\n" +
            "\tpublic virtual int Area => 1;\n" +
            "\n" +
            "\tpublic virtual int Scale(int factor)\n" +
            "\t{\n" +
            "\t\treturn factor;\n" +
            "\t}\n" +
            "}\n",
            await Decompile("FSharpOverrides.Shape"));
        Assert.Contains("\tpublic abstract int Value { get; }\n", await Decompile("FSharpOverrides.Plain"));

        // The overrides keep the word.
        string square = await Decompile("FSharpOverrides.Square");
        Assert.Contains("\tpublic override int Area => 4;\n", square);
        Assert.Contains("\tpublic override int Scale(int factor)\n", square);
        Assert.Contains("\tpublic override string ToString()\n", square);
        Assert.Contains("\tpublic override string Message => \"fault\";\n", await Decompile("FSharpOverrides.Fault"));
    }

    [Fact]
    public async Task Decompile_WritesAnFSharpExplicitImplementationAsCSharpDoes()
    {
        // The F# compiler writes a class's implementation of IDisposable.Dispose private, virtual and
        // not sealed. C# writes an explicit implementation without virtual, and decompiled code
        // without an accessibility, where the decompiler alone writes protected virtual.
        Assert.Equal(
            "2 members of public class FSharpOverrides.Resource : IDisposable:\n" +
            "2 methods:\n" +
            "  public Resource()\n" +
            "  private void System.IDisposable.Dispose()",
            await ListMembers("FSharpOverrides.Resource"));
        string resource = await Decompile("FSharpOverrides.Resource");
        Assert.Contains("\n\tvoid IDisposable.Dispose()\n", resource);
        Assert.DoesNotContain("virtual", resource);
    }

    [Fact]
    public async Task Decompile_WritesAnFSharpImplementationThatIsNotANewSlotWithoutSealed()
    {
        // The F# compiler writes a union's implementation of IComparable<T>.CompareTo final and
        // without the new-slot flag. The decompiler finds no base member and writes sealed, or
        // virtual sealed in a class that is not sealed, which C# does not allow on a member that
        // overrides nothing; the member list writes no word.
        var fsharpCore = Path.Combine(Path.GetDirectoryName(_overridesPath)!, "FSharp.Core.dll");
        string compareTo = await CallToolText("decompile", new()
        {
            ["assembly"] = fsharpCore,
            ["type_name"] = "Microsoft.FSharp.Collections.FSharpList<T>",
            ["member_name"] = "CompareTo",
            ["parameter_types"] = new[] { "FSharpList<T>" },
        });
        Assert.Contains("\npublic int CompareTo(FSharpList<T> obj)\n", compareTo);

        // An abstract method without the flag, which the decompiler writes abstract virtual.
        Assert.Contains("\npublic abstract void Completed();\n", await CallToolText("decompile", new()
        {
            ["assembly"] = fsharpCore,
            ["type_name"] = "Microsoft.FSharp.Control.ObservableModule.BasicObserver<T>",
            ["member_name"] = "Completed",
        }));
        Assert.Contains("  public int CompareTo(FSharpList<T> obj)\n", await CallToolText("list_members", new()
        {
            ["assembly"] = fsharpCore,
            ["type_name"] = "Microsoft.FSharp.Collections.FSharpList<T>",
            ["name_contains"] = "CompareTo",
        }) + "\n");
    }

    [Fact]
    public async Task CallSites_OfAnOverrideOfAnFSharpSlot_ListTheCallsThroughTheSlot()
    {
        Assert.Equal(
            "1 call to FSharpOverrides.Square.get_Area():\n" +
            "FSharpOverrides.Use.area(Square)\n" +
            "  square.Area\n" +
            "Override: code can call FSharpOverrides.Shape.get_Area() instead; listed are those calls whose " +
            "receiver's type is FSharpOverrides.Square or derives from it.",
            await Analyze("FSharpOverrides.Square", "get_Area", "call_sites"));
        Assert.Equal(
            "1 call to FSharpOverrides.Square.Scale(int):\n" +
            "FSharpOverrides.Use.scale(Square)\n" +
            "  square.Scale(3)\n" +
            "Override: code can call FSharpOverrides.Shape.Scale(int) instead; listed are those calls whose " +
            "receiver's type is FSharpOverrides.Square or derives from it.",
            await Analyze("FSharpOverrides.Square", "Scale", "call_sites"));

        // The member that introduces the slot overrides nothing, so its answer ends without the line.
        Assert.Equal(
            "1 call to FSharpOverrides.Shape.get_Area():\n" +
            "FSharpOverrides.Use.area(Square)\n" +
            "  square.Area",
            await Analyze("FSharpOverrides.Shape", "get_Area", "call_sites"));

        // An override of System.Object's member, which another assembly defines, is answered as before.
        Assert.Equal(
            "No calls to FSharpOverrides.Square.ToString()\n" +
            "Override: code can call the System.Object member it overrides instead, which another assembly " +
            "defines, so those calls are not counted here.",
            await Analyze("FSharpOverrides.Square", "ToString", "call_sites"));
    }

    [Fact]
    public async Task UsedBy_OfAnOverrideOfAnFSharpSlot_NamesTheSlot()
    {
        Assert.Equal(
            "No users of FSharpOverrides.Square.Area [declared] (via get_Area)\n" +
            "Override: code can call FSharpOverrides.Shape.Area instead, so only references to this override " +
            "are listed; 'call_sites' on get_Area lists those calls whose receiver's type is " +
            "FSharpOverrides.Square or derives from it.",
            await Analyze("FSharpOverrides.Square", "Area", "used_by"));
    }

    [Fact]
    public async Task OverriddenBy_ListsTheOverrideAnObjectExpressionWritesWithoutAPropertyRow()
    {
        Assert.Equal(
            "2 overrides of FSharpOverrides.Plain.Value [declared]:\n" +
            "FSharpOverrides.Fixed.Value\n" +
            "FSharpOverrides.Use.make@42.get_Value()",
            await Analyze("FSharpOverrides.Plain", "Value", "overridden_by", includeCompilerGenerated: true));
        Assert.Equal(
            "2 overrides of FSharpOverrides.Plain.get_Value() [declared]:\n" +
            "FSharpOverrides.Fixed.get_Value()\n" +
            "FSharpOverrides.Use.make@42.get_Value()",
            await Analyze("FSharpOverrides.Plain", "get_Value", "overridden_by", includeCompilerGenerated: true));
        Assert.Equal(
            "1 override of FSharpOverrides.Shape.Area [declared]:\n" +
            "FSharpOverrides.Square.Area",
            await Analyze("FSharpOverrides.Shape", "Area", "overridden_by"));

        // An object expression overrides a property with a getter and a setter by two methods, and
        // its class is listed once, as a class that declares the property is.
        Assert.Equal(
            "1 override of FSharpOverrides.Gauge.Level [declared]:\n" +
            "FSharpOverrides.Reach.gauge@54.get_Level()",
            await Analyze("FSharpOverrides.Gauge", "Level", "overridden_by", includeCompilerGenerated: true));
    }

    private Task<string> ListMembers(string typeName) =>
        CallToolText("list_members", new()
        {
            ["assembly"] = _overridesPath, ["type_name"] = typeName, ["accessibility"] = "all",
        });

    private Task<string> Decompile(string typeName) =>
        CallToolText("decompile", new() { ["assembly"] = _overridesPath, ["type_name"] = typeName });

    private Task<string> Analyze(string typeName, string memberName, string kind, bool includeCompilerGenerated = false) =>
        CallToolText("analyze", new()
        {
            ["assembly"] = _overridesPath,
            ["type_name"] = typeName,
            ["member_name"] = memberName,
            ["kind"] = kind,
            ["include_compiler_generated"] = includeCompilerGenerated,
        });

    private async Task<string> CallToolText(string toolName, Dictionary<string, object?> arguments)
    {
        CallToolResult result = await _server.Client.CallToolAsync(toolName, arguments);
        string text = string.Join(
            "\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));
        Assert.True(result.IsError != true, $"Tool '{toolName}' returned an error: {text}");
        return text;
    }
}
