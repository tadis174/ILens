using ModelContextProtocol.Protocol;

namespace Tests;

/// <summary>
/// End-to-end tests for answers about an assembly whose class Shop.Item derives from a class whose
/// signature names an array of rank 0, which <see cref="UndecodableBaseAssembly"/> writes. The
/// decompiler's type system reads that array as one of rank 1, a type the row does not name, so
/// ILens cannot read Item's base types, nor those of Shop.Sub, which derives from Item. A question
/// that walks every class of the assembly passes the two over and ends with a line that names Item;
/// a question about Item or Sub that needs their base types is an error that names Item.
/// </summary>
public sealed class UndecodableBaseTests : IClassFixture<ILensServerFixture>
{
    private const string NotChecked =
        "Not checked: Shop.Item and the classes derived from it; the base types of Shop.Item cannot be decoded";

    private readonly ILensServerFixture _server;

    public UndecodableBaseTests(ILensServerFixture server)
    {
        _server = server;
    }

    [Theory]
    [InlineData("Shop.Plain", "Use", "used_by",
        "2 users of Shop.Plain.Use() [declared]:\nShop.Caller.Run(Plain, IUse)\nShop.Sub.Use()\n" +
        "Implementation: code can call Shop.IUse.Use() instead; ask about that member for its uses.\n" +
        "Not checked: whether it implements more interface members; the base types of Shop.Item cannot be decoded")]
    [InlineData("Shop.Plain", "Use", "call_sites",
        "2 calls to Shop.Plain.Use():\nShop.Caller.Run(Plain, IUse)\n  plain.Use()\nShop.Sub.Use()\n  new Plain().Use()\n" +
        "Implementation: code can call Shop.IUse.Use() instead; ask about that member for its uses.\n" +
        "Not checked: whether it implements more interface members; the base types of Shop.Item cannot be decoded")]
    [InlineData("Shop.Plain", "Use", "overridden_by", "No overrides of Shop.Plain.Use() [declared]\n" + NotChecked)]
    [InlineData("Shop.Plain", "Use", "implements",
        "1 interface member implemented by Shop.Plain.Use() [declared]:\nShop.IUse.Use()\n" + NotChecked)]
    [InlineData("Shop.IUse", "Use", "implemented_by",
        "1 implementation of Shop.IUse.Use() [declared]:\nShop.Plain.Use()\n" + NotChecked)]
    [InlineData("Shop.IUse", null, "implemented_by", "1 implementation of Shop.IUse:\nShop.Plain\n" + NotChecked)]
    public async Task AQuestionThatWalksEveryClass_PassesOverTheClassesWhoseBaseTypesCannotBeRead_AndNamesThem(
        string typeName, string? memberName, string kind, string expected)
    {
        var path = UndecodableBaseAssembly.Write(broken: true);
        try
        {
            var arguments = new Dictionary<string, object?> { ["assembly"] = path, ["type_name"] = typeName, ["kind"] = kind };
            if (memberName is not null)
                arguments["member_name"] = memberName;
            Assert.Equal(expected, await CallToolText("analyze", arguments));
        }
        finally
        {
            UndecodableBaseAssembly.TryDelete(path);
        }
    }

    [Fact]
    public async Task Compare_OfTheWholeAssembly_ReadsTheBaseTypeThatCannotBeDecodedAsUnknown()
    {
        var a = UndecodableBaseAssembly.Write(broken: false);
        var b = UndecodableBaseAssembly.Write(broken: true);
        try
        {
            // Item's constructor calls the constructor of its base class, whose class is the
            // specification that changed, so its IL changed too. Its C# reads alike, since the
            // call to the base constructor is implicit there.
            Assert.Equal("1 changed type:\n~ Shop.Item [metadata,il]",
                await CallToolText("compare", new() { ["assembly_a"] = a, ["assembly_b"] = b }));
        }
        finally
        {
            UndecodableBaseAssembly.TryDelete(a, b);
        }
    }

    // Item's declaration cannot be written in the broken build, so its side of the declaration
    // line says why; its members compare as in any type.
    [Fact]
    public async Task Compare_OfTheClassWhoseBaseTypesCannotBeDecoded_SaysSoInItsDeclarationLine()
    {
        var a = UndecodableBaseAssembly.Write(broken: false);
        var b = UndecodableBaseAssembly.Write(broken: true);
        try
        {
            Assert.Equal(
                "1 member change in Shop.Item:\n~ public Item() [il]\n" +
                "Declaration: public class Shop.Item : System.Collections.Generic.List<int[,]> → " +
                "Shop.Item, whose base types cannot be decoded",
                await CallToolText("compare", new() { ["assembly_a"] = a, ["assembly_b"] = b, ["type_name"] = "Shop.Item" }));
        }
        finally
        {
            UndecodableBaseAssembly.TryDelete(a, b);
        }
    }

    [Theory]
    [InlineData("list_members", "Shop.Item", null)]
    [InlineData("decompile", "Shop.Sub", "Use")]
    [InlineData("analyze", "Shop.Item", "Use")]
    public async Task AQuestionThatNeedsTheBaseTypesOfAClassThatCannotBeRead_IsAnErrorThatNamesIt(
        string tool, string typeName, string? memberName)
    {
        var path = UndecodableBaseAssembly.Write(broken: true);
        try
        {
            var arguments = new Dictionary<string, object?> { ["assembly"] = path, ["type_name"] = typeName };
            if (memberName is not null)
                arguments["member_name"] = memberName;
            if (tool == "analyze")
                arguments["kind"] = "overridden_by";
            Assert.Equal("Error: ArgumentException: The base types of Shop.Item cannot be decoded.",
                await CallToolError(tool, arguments));
        }
        finally
        {
            UndecodableBaseAssembly.TryDelete(path);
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

    private async Task<string> CallToolError(string toolName, Dictionary<string, object?> arguments)
    {
        CallToolResult result = await _server.Client.CallToolAsync(toolName, arguments);
        string text = string.Join(
            "\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));
        Assert.True(result.IsError, $"Expected an error from '{toolName}', got: {text}");
        return text;
    }
}
