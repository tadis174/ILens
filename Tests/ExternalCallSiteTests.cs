using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Tests;

/// <summary>
/// End-to-end tests for call_sites on a method of a type the inspected assembly does not
/// define. The ExternalUser fixture calls ExternalLib's Widget, Gadget and Native. ExternalLib.dll
/// lands only in the References folder of the test output, so the shared server lists the calls
/// from ExternalUser's own references alone, while the second server, which has that folder as
/// an allow-root, also reads the parameters' names from ExternalLib.
/// </summary>
public sealed class ExternalCallSiteTests
    : IClassFixture<ILensServerFixture>, IClassFixture<ReferencesServerFixture>
{
    private readonly ILensServerFixture _shared;
    private readonly ReferencesServerFixture _references;
    private readonly string _userPath;

    public ExternalCallSiteTests(ILensServerFixture shared, ReferencesServerFixture references)
    {
        _shared = shared;
        _references = references;
        _userPath = Path.Combine(Path.GetDirectoryName(shared.AssemblyPath)!, "ExternalUser.dll");
    }

    // The calls and their arguments are in the assembly asked about, whether or not the library
    // that defines the method is read. A name means every overload the assembly calls, a hint
    // one of them, and the type's own name its constructors.
    [Theory]
    [InlineData("ExternalLib.Widget", "Paint", null,
        "2 calls to ExternalLib.Widget.Paint (2 overloads):\nExternalUser.Consumer.MakeWidget()\n  {0}.Paint()\n  {0}.Paint(2)")]
    [InlineData("ExternalLib.Widget", "Paint", 1,
        "1 call to ExternalLib.Widget.Paint(int):\nExternalUser.Consumer.MakeWidget()\n  {0}.Paint(2)")]
    [InlineData("ExternalLib.Gadget`1", "Add", null,
        "2 calls to ExternalLib.Gadget<>.Add(!0):\nExternalUser.Consumer.UseGadgets()\n" +
        "  new Gadget<int>().Add(1)\n  new Gadget<string>().Add(\"a\")")]
    [InlineData("ExternalLib.Widget", "Widget", null,
        "3 calls to ExternalLib.Widget..ctor (2 overloads):\nExternalUser.Consumer.InLambda()\n  new Widget()\n" +
        "ExternalUser.Consumer.MakeWidget()\n  new Widget(3)\nExternalUser.DerivedWidget..ctor()\n  : base(1)")]
    public async Task CallSites_OnAMethodOfAnotherAssembly_ListsEachCallWithItsArguments(
        string typeName, string memberName, int? parameterCount, string expected)
    {
        var arguments = Arguments(typeName, memberName);
        if (parameterCount is { } count)
            arguments["parameter_count"] = count;

        // The decompiler names the local after the type it reads, which it knows only where it
        // read the library.
        // It also shows there alone whether code reaches a method another way, a constructor aside.
        string notChecked = memberName == "Widget" ? "" : "\n" + RouteLines.NotChecked(memberName);
        Assert.Equal(string.Format(expected, "val") + notChecked, await CallToolText(_shared.Client, arguments));
        Assert.Equal(string.Format(expected, "widget"), await CallToolText(_references.Client, arguments));
    }

    [Fact]
    public async Task CallSites_ByParameterOnAMethodOfAnotherAssembly_ShowsTheArgumentWhereTheLibraryIsRead()
    {
        var arguments = Arguments("ExternalLib.Widget", "Paint");
        arguments["parameter_count"] = 1;
        arguments["parameter_name"] = "times";

        Assert.Equal(
            "1 call to ExternalLib.Widget.Paint(int), argument for times:\nExternalUser.Consumer.MakeWidget()\n  2",
            await CallToolText(_references.Client, arguments));

        // Without the library the parameters have no names to select by, and an empty or
        // guessed answer would read as one.
        CallToolResult result = await _shared.Client.CallToolAsync("analyze", arguments);
        Assert.True(result.IsError == true);
        Assert.Equal(
            "Error: ArgumentException: The names and defaults of the parameters of ExternalLib.Widget.Paint are in " +
            "the library that defines ExternalLib.Widget, and ILens could not load ExternalLib, Version=1.0.0.0; " +
            "omit parameter_name and non_default_only to list every call with every argument.",
            Text(result));
    }

    // A call through base. in a lambda is made by a method the compiler adds to pass it on. The
    // decompiler folds that method into the lambda only where it reads the base class, and
    // otherwise writes it apart, where the call is counted under the lambda's member but shown
    // in the added method, so the answer says it did not show it rather than drop it.
    [Fact]
    public async Task CallSites_ThroughBaseInALambda_IsShownWhereTheLibraryIsRead_AndCountedAsNotShownElsewhere()
    {
        var arguments = Arguments("ExternalLib.BaseCalls.Hatch", "Lift");

        Assert.Equal(
            "1 call to ExternalLib.BaseCalls.Hatch.Lift(int):\nExternalUser.BaseCalls.Trapdoor.Later(int)\n  base.Lift(height)",
            await CallToolText(_references.Client, arguments));
        Assert.Equal(
            "0 calls to ExternalLib.BaseCalls.Hatch.Lift(int)\n" +
            "Not shown: 1 call in 1 member, which the decompiled C# does not show as a call:\n" +
            "  ExternalUser.BaseCalls.Trapdoor.Later(int)\n" + RouteLines.NotChecked("Lift"),
            await CallToolText(_shared.Client, arguments));
    }

    // Applying an attribute passes its constructor's arguments and sets a property by name without
    // a call, so the answer counts those uses after the calls, each attribute once, and only for
    // the overloads it lists. A setter only attributes use has no call to list at all.
    [Theory]
    [InlineData("TraitAttribute", "set_Caption", null,
        "No calls to ExternalLib.TraitAttribute.set_Caption\nNot shown: 1 use as an attribute; used_by lists it")]
    [InlineData("SealAttribute", "SealAttribute", null,
        "1 call to ExternalLib.SealAttribute..ctor (2 overloads):\nExternalUser.Applied.Sealed.Make()\n  new SealAttribute(2)\n" +
        "Not shown: 2 uses as an attribute; used_by lists them")]
    [InlineData("SealAttribute", "SealAttribute", "rank",
        "1 call to ExternalLib.SealAttribute..ctor(int), argument for rank:\nExternalUser.Applied.Sealed.Make()\n  2\n" +
        "Not shown: 1 use as an attribute; used_by lists it")]
    public async Task CallSites_OnAnAttributeOfAnotherAssembly_CountsItsUsesAsAnAttribute(
        string typeName, string memberName, string? parameterName, string expected)
    {
        var arguments = Arguments("ExternalLib." + typeName, memberName);
        if (parameterName is not null)
            arguments["parameter_name"] = parameterName;

        Assert.Equal(expected, await CallToolText(_references.Client, arguments));
    }

    [Fact]
    public async Task CallSites_OnAMethodTheAssemblyDoesNotCall_AnswersNoCallsAndWhatItDoesReference()
    {
        Assert.Equal(
            "No calls to ExternalLib.Widget.Nope\n" +
            "This assembly references no member Nope of ExternalLib.Widget. It references: .ctor, Changed, Count, Label, Paint, Size.\n" +
            "Not checked: whether code reaches Nope through a base type or an interface; ILens could not load ExternalLib, Version=1.0.0.0",
            await CallToolText(_shared.Client, Arguments("ExternalLib.Widget", "Nope")));
    }

    private Dictionary<string, object?> Arguments(string typeName, string memberName) => new()
    {
        ["assembly"] = _userPath,
        ["type_name"] = typeName,
        ["member_name"] = memberName,
        ["kind"] = "call_sites",
    };

    private static async Task<string> CallToolText(McpClient client, Dictionary<string, object?> arguments)
    {
        CallToolResult result = await client.CallToolAsync("analyze", arguments);
        Assert.True(result.IsError != true, $"analyze returned an error: {Text(result)}");
        return Text(result);
    }

    private static string Text(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));
}
