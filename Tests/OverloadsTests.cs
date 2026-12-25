using ModelContextProtocol.Protocol;

namespace Tests;

/// <summary>
/// End-to-end tests for decompile of a name several methods share: the code of all of them
/// where it is short, each as decompile shows it alone, and otherwise the error that asks to
/// choose one. The error's own wording is tested through analyze, which always gives it.
/// </summary>
public sealed class OverloadsTests : IClassFixture<ILensServerFixture>
{
    private readonly ILensServerFixture _server;

    public OverloadsTests(ILensServerFixture server)
    {
        _server = server;
    }

    // The fixture, the type and the name, a hint that fits all of the methods or none, and the
    // hint that selects each of them, by its parameter types, or its return type after an arrow.
    public static TheoryData<string, string, string, string?, string[]> Shared => new()
    {
        { "CallShapes", "CallShapes.Ranks.Grid", "Take", null, ["int[]", "int[,]", "int[,,]"] },
        // Constructors, asked for by the type's name.
        { "ExplicitMembers", "ExplicitMembers.Names.Ctors", "Ctors", null, ["", "int"] },
        // Extension methods of a type this assembly defines, and of another library's.
        {
            "ExplicitMembers", "ExplicitMembers.Names.Stamped", "Stamp", null,
            ["ExplicitMembers.Names.Stamped", "ExplicitMembers.Names.Stamped|string"]
        },
        { "ModernUser", "System.String", "Initial", null, ["IEnumerable<char>", "ReadOnlySpan<char>"] },
        // Methods that differ in their return type alone.
        { "CallShapes", "CallShapes.Namesakes.Amount", "op_Explicit", null, ["→int", "→long", "→decimal"] },
        // A hint that fits two of them.
        {
            "CallShapes", "CallShapes.Namesakes.Basket", "Take", "Badge",
            ["CallShapes.Namesakes.Alpha.Badge", "CallShapes.Namesakes.Beta.Badge"]
        },
    };

    [Theory]
    [MemberData(nameof(Shared))]
    public async Task Decompile_ANameSeveralMethodsShare_ShowsEachAsAlone(
        string fixture, string typeName, string memberName, string? hint, string[] each)
    {
        var alone = new List<string>();
        foreach (var one in each)
            alone.Add(await Decompile(fixture, typeName, memberName, one));

        string all = await Decompile(fixture, typeName, memberName, hint);

        Assert.All(alone, code => Assert.StartsWith("// ", code));
        Assert.Equal(each.Length, alone.Distinct().Count());
        Assert.Equal($"// {each.Length} matching overloads:\n{string.Concat(alone)}", all);
    }

    // System.Convert has more than thirty overloads of ToString, whose code is long together.
    [Fact]
    public async Task Decompile_ANameWhoseMethodsAreLongTogether_AsksToChooseOne()
    {
        var (isError, text) = await Ask(_server.CoreLibPath, "System.Convert", "ToString", null);

        Assert.True(isError, text);
        Assert.Matches(@"^Error: ArgumentException: 'ToString' on System\.Convert has \d+ matching overloads; specify ", text);
    }

    // SameName.Overloaded has a field Value beside two methods Value, as C# does not allow: the
    // methods' code would read as all there is of the name. A hint asks for a method.
    [Fact]
    public async Task Decompile_ANameAFieldOfTheTypeBearsAsWell_AsksToChooseOne()
    {
        var path = SameNameAssembly.Write();
        try
        {
            var (isError, text) = await Ask(path, "SameName.Overloaded", "Value", null);
            Assert.True(isError, text);
            Assert.StartsWith("Error: ArgumentException: 'Value' on SameName.Overloaded has 2 matching overloads; ", text);

            var (_, hinted) = await Ask(path, "SameName.Overloaded", "Value", "int");
            Assert.StartsWith("// SameName.Overloaded.Value(int) → int\n", hinted);
        }
        finally
        {
            BurstShapedAssembly.TryDelete(path);
        }
    }

    private async Task<string> Decompile(string fixture, string typeName, string memberName, string? hint)
    {
        string path = Path.Combine(Path.GetDirectoryName(_server.AssemblyPath)!, $"{fixture}.dll");
        var (isError, text) = await Ask(path, typeName, memberName, hint);
        Assert.False(isError, text);
        return text;
    }

    private async Task<(bool IsError, string Text)> Ask(string assembly, string typeName, string memberName, string? hint)
    {
        var arguments = new Dictionary<string, object?>
        {
            ["assembly"] = assembly,
            ["type_name"] = typeName,
            ["member_name"] = memberName,
        };
        if (hint is ['→', .. var returnType])
            arguments["return_type"] = returnType;
        else if (hint is not null)
            arguments["parameter_types"] = hint.Split('|', StringSplitOptions.RemoveEmptyEntries);

        CallToolResult result = await _server.Client.CallToolAsync("decompile", arguments);
        return (result.IsError == true,
            string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text)));
    }
}
