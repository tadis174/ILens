using System.Text.RegularExpressions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Tests;

/// <summary>
/// End-to-end tests for the arguments <c>decompile</c> and <c>search_code</c> write for an
/// attribute the decompiler gives up on, as one given a value of an enum whose assembly the
/// server did not read. The shared server cannot read ExternalLib, which defines the enums; the
/// server with the References folder can, and its answers show what the first has to write but
/// for the enums' names. The ModernUser fixture's Painted.cs puts such an attribute on everything
/// an attribute can sit on and gives it arguments of every form.
/// </summary>
public sealed class AttributeArgumentTests : IClassFixture<ILensServerFixture>, IClassFixture<ReferencesServerFixture>
{
    private const string Painting = "ModernUser.Painting";
    private const string Unread = "/*Could not decode attribute arguments.*/";

    private readonly ILensServerFixture _shared;
    private readonly ReferencesServerFixture _references;
    private readonly string _testOutput;

    public AttributeArgumentTests(ILensServerFixture shared, ReferencesServerFixture references)
    {
        _shared = shared;
        _references = references;
        _testOutput = Path.GetDirectoryName(shared.AssemblyPath)!;
    }

    // Each type of Painted.cs, and members asked for alone, with the number of attributes that
    // take a value of the enum.
    [Theory]
    [InlineData("Fresco", null, 33)]
    [InlineData("Fresco", "Automatic", 2)]
    [InlineData("Fresco", "set_Automatic", 1)]
    [InlineData("Fresco", "Item", 3)]
    [InlineData("Fresco", "Happened", 3)]
    [InlineData("Fresco", "Local", 3)]
    [InlineData("Around<>", null, 2)]
    [InlineData("Around<>.Nested<>", null, 1)]
    [InlineData("Painter<>", null, 4)]
    [InlineData("Palette", null, 2)]
    [InlineData("Swatch", null, 4)]
    [InlineData("Forms", null, 9)]
    public async Task AnAttributeWithAnUnreadEnum_IsWrittenAsWithTheEnumButForItsName(string type, string? member, int attributes)
    {
        string read = await Decompile(_references.Client, "ModernUser", $"{Painting}.{type}", member);
        string unread = await Decompile(_shared.Client, "ModernUser", $"{Painting}.{type}", member);

        Assert.Equal(attributes, Regex.Count(read, @"\[(\w+: )?(Paint|Lined)\("));
        Assert.Contains("Coat.", read);
        Assert.Equal(
            read.Replace("Coat.Matte", "(Coat)0").Replace("Coat.Satin", "(Coat)1").Replace("Coat.Gloss", "(Coat)2"),
            unread);
    }

    // The attribute on the block's receiver stays as the decompiler writes it, since nothing in
    // the decompiled code says which row the receiver has; the block's member is written.
    [Fact]
    public async Task AnExtensionBlocksReceiver_KeepsTheComment()
    {
        string code = await Decompile(_shared.Client, "ModernUser", $"{Painting}.Brushes", null);

        Assert.Contains($"extension([Paint({Unread})] Fresco fresco)", code);
        Assert.Contains("[Paint((Coat)2)]", code);
        Assert.Contains("([Paint((Coat)1)] int times)", code);
    }

    // The enums of one byte, four and eight, before and after a typeof, set by name and as the
    // value of a type argument, and an attribute class with type parameters after whose first
    // argument the metadata library's decoder fails, whether or not an enum is read.
    [Theory]
    [InlineData("Labels.TypeofBesideOtherEnum", "[Label(typeof(Subject), (Finish)1)]")]
    [InlineData("Widths.ValueAfterTypeof", "[Gauge(typeof(Measured), (Grain)1)]")]
    [InlineData("Widths.ValueBeforeTypeof", "[Gauge((Grain)1, typeof(Measured))]")]
    [InlineData("Widths.ValueNamed", "[Gauge(Named = (Grain)1, Also = typeof(Measured))]")]
    [InlineData("Widths.WideValue", "[Gauge(typeof(Measured), (Reach)1L)]")]
    [InlineData("Widths.ValueOfATypeArgument", "[Paired<string, Grain>((Grain)1, typeof(Measured))]")]
    [InlineData("Generics.AfterAClass", "[Ordered<Lead, int>(1, typeof(Topic))]")]
    [InlineData("Generics.AfterAConstructedTypeWithAnEnumValue", "[Ordered<List<Lead>, DateTimeKind>(DateTimeKind.Utc, typeof(Topic))]")]
    public async Task AnAttributesArguments_AreWrittenInEveryPosition(string type, string attribute)
    {
        Assert.Contains(attribute, await Decompile(_shared.Client, "ExternalUser", $"ExternalUser.{type}", null));
    }

    // A folder can hold the library the assembly names as its core library without the one that
    // library passes the classes on to. System.Type is then known by its name alone.
    [Fact]
    public async Task ATypeArgument_IsWrittenWhereTheCoreLibraryPassesTypeOnToAnUnreadOne()
    {
        string root = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), "ILens-facade-" + Guid.NewGuid().ToString("N"))).FullName;
        string user = Path.Combine(root, "ExternalUser.dll");
        File.Copy(Path.Combine(_testOutput, "ExternalUser.dll"), user);
        ForwardingAssembly.Write(root, "netstandard", new Version(2, 0, 0, 0), "UnreadCore", new Version(1, 0, 0, 0),
            ("System", "Type"), ("System", "Object"), ("System", "Attribute"), ("System", "Enum"));
        try
        {
            var transport = new StdioClientTransport(new StdioClientTransportOptions
            {
                Name = "ILens-facade",
                Command = ILensServerFixture.ResolveILensExecutable(),
                Arguments = ["--allow-root", root],
            });
            await using var client = await ILensServerFixture.ConnectAsync(transport);

            Assert.Contains("[Gauge(typeof(Measured), (Grain)1)]", await Decompile(client, user, "ExternalUser.Widths.ValueAfterTypeof", null));
            Assert.Contains("[Gauge(typeof(Measured), (Reach)1L)]", await Decompile(client, user, "ExternalUser.Widths.WideValue", null));
        }
        finally
        {
            await ILensServerFixture.DeleteWhenReleased(root);
        }
    }

    // Bytes that fit two widths of the enum's value, which name different classes or set
    // different members, are not guessed.
    [Theory]
    [InlineData("Widths.ReadTwoWays", $"[Gauge({Unread})]")]
    [InlineData("SetByName.LevelSetOrNot", $"[Sized({Unread})]")]
    public async Task AnAttributeThatReadsTwoWays_KeepsTheComment(string type, string attribute)
    {
        Assert.Contains(attribute, await Decompile(_shared.Client, "ExternalUser", $"ExternalUser.{type}", null));
    }

    [Fact]
    public async Task SearchCode_FindsWhatTheAttributeWasGiven()
    {
        CallToolResult result = await _shared.Client.CallToolAsync("search_code", new Dictionary<string, object?>
        {
            ["assembly"] = Path.Combine(_testOutput, "ExternalUser.dll"),
            ["namespace"] = "ExternalUser.Labels",
            ["regex"] = "[(]Finish[)]1",
        });

        Assert.Equal(
            "4 lines matching [(]Finish[)]1 in namespace ExternalUser.Labels:\n" +
            "ExternalUser.Labels.OtherEnumAlone\n  [Label((Finish)1)]\n" +
            "ExternalUser.Labels.OtherEnumAlone.Method()\n  [Label((Finish)1)]\n" +
            "ExternalUser.Labels.TypeofBesideOtherEnum\n  [Label(typeof(Subject), (Finish)1)]\n" +
            "ExternalUser.Labels.TypeofOnMethods.BesideOtherEnum()\n  [Label(typeof(Subject), (Finish)1)]",
            Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
    }

    private async Task<string> Decompile(McpClient client, string assembly, string type, string? member)
    {
        var arguments = new Dictionary<string, object?>
        {
            ["assembly"] = Path.IsPathRooted(assembly) ? assembly : Path.Combine(_testOutput, assembly + ".dll"),
            ["type_name"] = type,
        };
        if (member is not null)
            arguments["member_name"] = member;
        CallToolResult result = await client.CallToolAsync("decompile", arguments);
        Assert.NotEqual(true, result.IsError);
        return Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
    }
}
