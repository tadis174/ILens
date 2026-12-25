using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Tests;

/// <summary>
/// End-to-end tests for a lookup by name through an interface, which finds the members of its base
/// interfaces as C# does: each base interface is a level of the walk after the interface, before
/// its own base interfaces, a member a derived interface declares hides its base interfaces'
/// members of the name, and a name two base interfaces declare that do not derive from one
/// another is an error, as C# finds it ambiguous, with methods alone the overload error unless
/// they share their signature. A member of another library's base interface is the error that
/// names its file, as a member of another library's base class is, and analyze through another
/// library's type answers for the base type that declares an inherited member, as the code names
/// it, where the assembly references that type, with a hint held exactly first, against a generic
/// overload where no other fits, and a constructor looked for on the type alone. The fixtures are
/// the namespace InterfaceShapes.BaseInterfaces in Tests/Fixtures/InterfaceShapes/BaseInterfaces.cs,
/// ExternalUser's IOwnStand and OwnStandReader over ExternalLib's ITallStand, ExternalUser's
/// DepthReader, GapReader, FitReader, GripReader and HangerMaker over ExternalLib's DepthSensor,
/// Caliper and its derived classes, Lathe, IFrontBack, Collet, Washer, Vise and CoatHanger, read by
/// the server that holds ExternalLib, and ExternalUser's IOwnFrontBack over IFront and IBack, read
/// by the server that does not.
/// </summary>
public sealed class BaseInterfaceTests : IClassFixture<ILensServerFixture>, IClassFixture<ReferencesServerFixture>
{
    private const string Ns = "InterfaceShapes.BaseInterfaces";

    private readonly ILensServerFixture _server;
    private readonly ReferencesServerFixture _references;
    private readonly string _shapesPath;
    private readonly string _externalUserPath;
    private readonly string _externalLibPath;

    public BaseInterfaceTests(ILensServerFixture server, ReferencesServerFixture references)
    {
        _server = server;
        _references = references;
        var fixtures = Path.GetDirectoryName(_server.AssemblyPath)!;
        _shapesPath = Path.Combine(fixtures, "InterfaceShapes.dll");
        _externalUserPath = Path.Combine(fixtures, "ExternalUser.dll");
        _externalLibPath = Path.Combine(fixtures, "References", "ExternalLib.dll");
    }

    [Theory]
    [InlineData("IOwnList", "Size", $"// {Ns}.IOwnList.Size [inherited from {Ns}.IOwnBase]\nint Size {{ get; }}\n")]
    [InlineData("IOwnDeep", "Size", $"// {Ns}.IOwnDeep.Size [inherited from {Ns}.IOwnBase]\nint Size {{ get; }}\n")]
    [InlineData("IOwnList", "Grow", $"// {Ns}.IOwnList.Grow(int) → void [inherited from {Ns}.IOwnBase]\nvoid Grow(int by);\n")]
    [InlineData("IDiamond", "Peak", $"// {Ns}.IDiamond.Peak [inherited from {Ns}.ITop]\nint Peak {{ get; }}\n")]
    [InlineData("IHide", "Size", $"// {Ns}.IHide.Size\nnew int Size {{ get; }}\n")]
    public async Task Decompile_ThroughAnInterface_FindsWhatItsBaseInterfacesDeclare(
        string typeName, string memberName, string expected)
    {
        Assert.Equal(expected, await CallToolText(_server.Client, "decompile", new()
        {
            ["assembly"] = _shapesPath,
            ["type_name"] = $"{Ns}.{typeName}",
            ["member_name"] = memberName,
        }));
    }

    [Fact]
    public async Task Decompile_ThroughAnInterface_AnEventOfABaseInterfaceIsFound()
    {
        var text = await CallToolText(_server.Client, "decompile", new()
        {
            ["assembly"] = _shapesPath,
            ["type_name"] = $"{Ns}.IOwnList",
            ["member_name"] = "Changed",
        });
        Assert.StartsWith($"// {Ns}.IOwnList.Changed [inherited from {Ns}.IOwnBase]\n", text);
        Assert.Contains("event EventHandler Changed;", text);
    }

    // ILeft and IRight both declare Value, and neither derives from the other.
    [Fact]
    public async Task Decompile_ANameTwoUnrelatedBaseInterfacesDeclare_IsAnErrorNamingBoth()
    {
        var (isError, text) = await CallTool(_server.Client, "decompile", new()
        {
            ["assembly"] = _shapesPath,
            ["type_name"] = $"{Ns}.IBoth",
            ["member_name"] = "Value",
        });
        Assert.True(isError);
        Assert.Equal(
            $"Error: ArgumentException: Member 'Value' on {Ns}.IBoth is ambiguous, as C# finds it: base interfaces that " +
            $"do not derive from one another declare {Ns}.ILeft.Value, {Ns}.IRight.Value. Ask for it through the " +
            "interface that declares the one meant.",
            text);
    }

    // IReadA declares Read(int) and IReadB Read(string), and neither derives from the other: C#
    // takes both as overloads, so the name alone names two methods, and a hint picks one.
    [Fact]
    public async Task Decompile_MethodsOfANameTwoUnrelatedBaseInterfacesDeclare_AreOverloadsAHintPicks()
    {
        var (isError, text) = await CallTool(_server.Client, "decompile", new()
        {
            ["assembly"] = _shapesPath,
            ["type_name"] = $"{Ns}.IReadBoth",
            ["member_name"] = "Read",
        });
        Assert.True(isError);
        Assert.StartsWith($"Error: ArgumentException: 'Read' on {Ns}.IReadBoth has 2 matching overloads; ", text);
        Assert.EndsWith($": {Ns}.IReadA.Read(int), {Ns}.IReadB.Read(string).", text);

        Assert.Equal(
            $"// {Ns}.IReadBoth.Read(string) → void [inherited from {Ns}.IReadB]\nvoid Read(string text);\n",
            await CallToolText(_server.Client, "decompile", new()
            {
                ["assembly"] = _shapesPath,
                ["type_name"] = $"{Ns}.IReadBoth",
                ["member_name"] = "Read",
                ["parameter_types"] = new[] { "string" },
            }));
    }

    // IWriteA and IWriteB both declare Write(int): C# finds a call ambiguous, and no hint tells
    // the two apart.
    [Theory]
    [InlineData(null)]
    [InlineData("int")]
    public async Task Decompile_MethodsOfOneSignatureTwoUnrelatedBaseInterfacesDeclare_IsAnErrorNamingBoth(string? parameterType)
    {
        var arguments = new Dictionary<string, object?>
        {
            ["assembly"] = _shapesPath,
            ["type_name"] = $"{Ns}.IWriteBoth",
            ["member_name"] = "Write",
        };
        if (parameterType is not null)
            arguments["parameter_types"] = new[] { parameterType };
        var (isError, text) = await CallTool(_server.Client, "decompile", arguments);
        Assert.True(isError);
        Assert.Equal(
            $"Error: ArgumentException: Member 'Write' on {Ns}.IWriteBoth is ambiguous, as C# finds it: base interfaces that " +
            $"do not derive from one another declare {Ns}.IWriteA.Write(int), {Ns}.IWriteB.Write(int). Ask for it through " +
            "the interface that declares the one meant.",
            text);
    }

    // IPutDerived declares Put(string) and IPutBase Put(int): without a hint the derived
    // interface's overload answers, with one the base interface's that fits it.
    [Theory]
    [InlineData(null, $"// {Ns}.IPutDerived.Put(string) → void\nvoid Put(string value);\n")]
    [InlineData("int", $"// {Ns}.IPutDerived.Put(int) → void [inherited from {Ns}.IPutBase]\nvoid Put(int value);\n")]
    public async Task Decompile_OverloadsOnTwoLevels_AHintReachesTheBaseInterfaces(string? parameterType, string expected)
    {
        var arguments = new Dictionary<string, object?>
        {
            ["assembly"] = _shapesPath,
            ["type_name"] = $"{Ns}.IPutDerived",
            ["member_name"] = "Put",
        };
        if (parameterType is not null)
            arguments["parameter_types"] = new[] { parameterType };
        Assert.Equal(expected, await CallToolText(_server.Client, "decompile", arguments));
    }

    // C# binds list.Size to the property IOwnList inherits and list.Size() to the extension
    // method, which a hint that the property's getter does not fit reaches.
    [Fact]
    public async Task UsedBy_AMemberOfABaseInterface_ComesBeforeAnExtensionMethodOfItsName()
    {
        Assert.Equal(
            $"2 users of {Ns}.IOwnBase.Size [inherited from {Ns}.IOwnBase] (via get_Size):\n" +
            $"{Ns}.InterfaceCallers.DeepSize(IOwnDeep)\n{Ns}.InterfaceCallers.OwnSize(IOwnList)",
            await CallToolText(_server.Client, "analyze", new()
            {
                ["assembly"] = _shapesPath,
                ["type_name"] = $"{Ns}.IOwnList",
                ["member_name"] = "Size",
                ["kind"] = "used_by",
            }));
        Assert.Equal(
            $"1 user of {Ns}.OwnListExtensions.Size(IOwnList) [extension method on {Ns}.IOwnList]:\n" +
            $"{Ns}.InterfaceCallers.OwnSizeCall(IOwnList)",
            await CallToolText(_server.Client, "analyze", new()
            {
                ["assembly"] = _shapesPath,
                ["type_name"] = $"{Ns}.IOwnList",
                ["member_name"] = "Size",
                ["parameter_types"] = new[] { "IOwnList" },
                ["kind"] = "used_by",
            }));
    }

    [Theory]
    [InlineData("IOwnList",
        $"3 members of public interface {Ns}.IOwnList : IOwnBase:\n" +
        "1 method:\n" +
        $"  public void Grow(int by)  [from {Ns}.IOwnBase]\n" +
        "1 property:\n" +
        $"  public int Size {{ get; }}  [from {Ns}.IOwnBase]\n" +
        "1 event:\n" +
        $"  public event EventHandler Changed  [from {Ns}.IOwnBase]")]
    [InlineData("IHide",
        $"3 members of public interface {Ns}.IHide : IOwnBase:\n" +
        "1 method:\n" +
        $"  public void Grow(int by)  [from {Ns}.IOwnBase]\n" +
        "1 property:\n" +
        "  public int Size { get; }\n" +
        "1 event:\n" +
        $"  public event EventHandler Changed  [from {Ns}.IOwnBase]")]
    [InlineData("IBoth",
        $"2 members of public interface {Ns}.IBoth : ILeft, IRight:\n" +
        "2 properties:\n" +
        $"  public int Value {{ get; }}  [from {Ns}.ILeft]\n" +
        $"  public int Value {{ get; }}  [from {Ns}.IRight]")]
    // Two constructions of IConsume<T>: the mark names the construction each member came by.
    [InlineData("IConsumeBoth",
        $"2 members of public interface {Ns}.IConsumeBoth : IConsume<int>, IConsume<string>:\n" +
        "2 methods:\n" +
        $"  public void Consume(T item)  [from {Ns}.IConsume<int>]\n" +
        $"  public void Consume(T item)  [from {Ns}.IConsume<string>]")]
    public async Task ListMembers_IncludeInherited_ListsWhatAnInterfacesBaseInterfacesDeclare(string typeName, string expected)
    {
        Assert.Equal(expected, await CallToolText(_server.Client, "list_members", new()
        {
            ["assembly"] = _shapesPath,
            ["type_name"] = $"{Ns}.{typeName}",
            ["include_inherited"] = true,
        }));
    }

    // IOwnStand, an interface of ExternalUser, inherits Height from ExternalLib's IStand through
    // ITallStand, as a class inherits a member of another library's base class.
    [Fact]
    public async Task Decompile_ThroughAnInterfaceOverAnotherLibrarysInterface_NamesTheFileOfTheMembersInterface()
    {
        var (isError, text) = await CallTool(_references.Client, "decompile", new()
        {
            ["assembly"] = _externalUserPath,
            ["type_name"] = "ExternalUser.Access.IOwnStand",
            ["member_name"] = "Height",
        });
        Assert.True(isError);
        Assert.Equal(
            "Error: ArgumentException: ExternalUser.Access.IOwnStand inherits ExternalLib.Access.IStand.Height from a base " +
            $"interface this assembly does not define; ExternalLib.Access.IStand comes from {_externalLibPath}.",
            text);
    }

    // The code names a member DepthSensor and ITallStand inherit by the type that declares it, so
    // the question through them is answered for that member; the method the compiler added to
    // Probe for IReading's getter passes the call on to Sensor's.
    [Theory]
    [InlineData("ExternalLib.Inherited.DepthSensor", "Peak",
        "2 users of ExternalLib.Inherited.Sensor.Peak (via get_Peak):\nExternalUser.Inherited.DepthReader.Read(DepthSensor)\n" +
        "ExternalUser.Inherited.Probe.ExternalUser.Inherited.IReading.get_Peak()")]
    [InlineData("ExternalLib.Access.ITallStand", "Height",
        "2 users of ExternalLib.Access.IStand.Height (via get_Height):\n" +
        "ExternalUser.Access.Keeper.Read(Lantern, ITallStand)\nExternalUser.Access.OwnStandReader.Read(IOwnStand)")]
    // Chuck's internal Twirl(int), which ExternalUser cannot name, does not stand in front of
    // Spindle's Twirl().
    [InlineData("ExternalLib.Inherited.Lathe", "Twirl",
        "1 user of ExternalLib.Inherited.Spindle.Twirl():\nExternalUser.Inherited.GapReader.Turn(Lathe)")]
    // Micrometer and Comparator declare Gap() and Gap(int) themselves, in two orders: a call of
    // their override names Caliper's Gap(), which is no use of the override, as for a class of
    // this assembly, so the answer names Caliper's.
    [InlineData("ExternalLib.Inherited.Micrometer", "Gap",
        "No users of ExternalLib.Inherited.Micrometer.Gap\nThis assembly references no member of ExternalLib.Inherited.Micrometer.\n" +
        "Override: code can call ExternalLib.Inherited.Caliper.Gap() instead; ask about that member for its uses.")]
    [InlineData("ExternalLib.Inherited.Comparator", "Gap",
        "No users of ExternalLib.Inherited.Comparator.Gap\nThis assembly references no member of ExternalLib.Inherited.Comparator.\n" +
        "Override: code can call ExternalLib.Inherited.Caliper.Gap() instead; ask about that member for its uses.")]
    public async Task UsedBy_ThroughAnotherLibrarysType_AnInheritedMemberIsAnsweredForTheTypeThatDeclaresIt(
        string typeName, string memberName, string expected)
    {
        Assert.Equal(expected, await CallToolText(_references.Client, "analyze", new()
        {
            ["assembly"] = _externalUserPath,
            ["type_name"] = typeName,
            ["member_name"] = memberName,
            ["kind"] = "used_by",
        }));
    }

    // FineVernier inherits Vernier's override Gap(), whose slot Caliper introduced, and Vernier's
    // own Gap(int): the code names each by the type that introduced it, so the name alone names
    // two methods, and a hint picks the type that answers.
    [Theory]
    [InlineData(null, null,
        "Error: ArgumentException: 'Gap' on ExternalLib.Inherited.FineVernier has 2 matching overloads; specify " +
        "parameter_count or parameter_types to disambiguate: ExternalLib.Inherited.Vernier.Gap(), ExternalLib.Inherited.Vernier.Gap(int).")]
    [InlineData(0, null,
        "3 users of ExternalLib.Inherited.Caliper.Gap():\nExternalUser.Inherited.GapReader.Compare(Comparator)\n" +
        "ExternalUser.Inherited.GapReader.Fine(FineVernier)\nExternalUser.Inherited.GapReader.Micro(Micrometer)")]
    [InlineData(null, "int",
        "1 user of ExternalLib.Inherited.Vernier.Gap(int):\nExternalUser.Inherited.GapReader.Fine(FineVernier)")]
    public async Task UsedBy_ThroughAnotherLibrarysType_OverloadsWhoseSlotsTwoTypesIntroduced_AreToldApartByAHint(
        int? parameterCount, string? parameterType, string expected)
    {
        var arguments = new Dictionary<string, object?>
        {
            ["assembly"] = _externalUserPath,
            ["type_name"] = "ExternalLib.Inherited.FineVernier",
            ["member_name"] = "Gap",
            ["kind"] = "used_by",
        };
        if (parameterCount is not null)
            arguments["parameter_count"] = parameterCount;
        if (parameterType is not null)
            arguments["parameter_types"] = new[] { parameterType };
        var (_, text) = await CallTool(_references.Client, "analyze", arguments);
        Assert.Equal(expected, text);
    }

    // A constructor is looked for on the type alone: Collet's is internal, which ExternalUser cannot
    // call, and Spindle's public one is not Collet's.
    [Fact]
    public async Task UsedBy_ThroughAnotherLibrarysType_AConstructorIsLookedForOnTheTypeAlone()
    {
        Assert.Equal(
            "No users of ExternalLib.Inherited.Collet..ctor\nThis assembly references no member of ExternalLib.Inherited.Collet.",
            await CallToolText(_references.Client, "analyze", new()
            {
                ["assembly"] = _externalUserPath,
                ["type_name"] = "ExternalLib.Inherited.Collet",
                ["member_name"] = ".ctor",
                ["kind"] = "used_by",
            }));
    }

    // ExternalUser creates a CoatHanger and names nothing of Hanger<T>, which declares the Hang
    // CoatHanger inherits: none of its code names that member, so the answer stays CoatHanger's,
    // with what the assembly does reference on it. It names the class Hanger without type
    // parameters, which is no reference to Hanger<T>.
    [Fact]
    public async Task UsedBy_ThroughAnotherLibrarysType_AMemberOfABaseTypeTheAssemblyDoesNotName_StaysTheTypes()
    {
        Assert.Equal(
            "No users of ExternalLib.Inherited.CoatHanger.Hang\n" +
            "This assembly references no member Hang of ExternalLib.Inherited.CoatHanger. It references: .ctor.",
            await CallToolText(_references.Client, "analyze", new()
            {
                ["assembly"] = _externalUserPath,
                ["type_name"] = "ExternalLib.Inherited.CoatHanger",
                ["member_name"] = "Hang",
                ["kind"] = "used_by",
            }));
    }

    // Nut's Fit(int?) fits (int) loosely and Bolt's Fit(int) exactly: the hint is held exactly first
    // through every base type, as through a type of this assembly.
    [Theory]
    [InlineData("int", "1 user of ExternalLib.Inherited.Bolt.Fit(int):\nExternalUser.Inherited.FitReader.Tighten(Washer)")]
    [InlineData("int?", "1 user of ExternalLib.Inherited.Nut.Fit(int?):\nExternalUser.Inherited.FitReader.Tighten(Washer)")]
    public async Task UsedBy_ThroughAnotherLibrarysType_AHintIsHeldExactlyFirst(string parameterType, string expected)
    {
        Assert.Equal(expected, await CallToolText(_references.Client, "analyze", new()
        {
            ["assembly"] = _externalUserPath,
            ["type_name"] = "ExternalLib.Inherited.Washer",
            ["member_name"] = "Fit",
            ["parameter_types"] = new[] { parameterType },
            ["kind"] = "used_by",
        }));
    }

    // Clamp declares Grip(string) and Grip<T>(T, T), and only the generic one takes two
    // parameters: a hint none of the methods without type parameters fits is held against the
    // generic ones as well, as through a type of this assembly.
    [Fact]
    public async Task UsedBy_ThroughAnotherLibrarysType_AHintThatFitsAGenericOverloadAlone_ReachesIt()
    {
        Assert.Equal(
            "1 user of ExternalLib.Inherited.Clamp.Grip<>(!!0, !!0):\nExternalUser.Inherited.GripReader.Hold(Vise)",
            await CallToolText(_references.Client, "analyze", new()
            {
                ["assembly"] = _externalUserPath,
                ["type_name"] = "ExternalLib.Inherited.Vise",
                ["member_name"] = "Grip",
                ["parameter_count"] = 2,
                ["kind"] = "used_by",
            }));
    }

    // The server that does not hold ExternalLib reads neither IFront nor IBack, and names both
    // where an answer leaves out what they declare.
    [Fact]
    public async Task ThroughAnInterfaceOverSeveralBaseInterfacesNotRead_TheAnswerNamesThemAll()
    {
        var listed = await CallToolText(_server.Client, "list_members", new()
        {
            ["assembly"] = _externalUserPath,
            ["type_name"] = "ExternalUser.Inherited.IOwnFrontBack",
            ["include_inherited"] = true,
        });
        Assert.Equal(
            "Not shown: what ExternalLib.Inherited.IFront, ExternalLib.Inherited.IBack and their base types declare; " +
            "ILens could not load ExternalLib, Version=1.0.0.0",
            listed.Split('\n')[^1]);

        var (isError, text) = await CallTool(_server.Client, "decompile", new()
        {
            ["assembly"] = _externalUserPath,
            ["type_name"] = "ExternalUser.Inherited.IOwnFrontBack",
            ["member_name"] = "Reach",
        });
        Assert.True(isError);
        Assert.Equal(
            "Error: ArgumentException: Member 'Reach' not found on ExternalUser.Inherited.IOwnFrontBack, the base types ILens " +
            "could load, or as an extension method; ExternalLib.Inherited.IFront, ExternalLib.Inherited.IBack and their base " +
            "types were not searched, since ILens could not load ExternalLib, Version=1.0.0.0.",
            text);
    }

    // IFront and IBack both declare Reach, so C# finds it ambiguous through IFrontBack, as through
    // an interface of the assembly.
    [Fact]
    public async Task UsedBy_ThroughAnotherLibrarysInterface_ANameTwoUnrelatedBaseInterfacesDeclare_IsAnErrorNamingBoth()
    {
        var (isError, text) = await CallTool(_references.Client, "analyze", new()
        {
            ["assembly"] = _externalUserPath,
            ["type_name"] = "ExternalLib.Inherited.IFrontBack",
            ["member_name"] = "Reach",
            ["kind"] = "used_by",
        });
        Assert.True(isError);
        Assert.Equal(
            "Error: ArgumentException: Member 'Reach' on ExternalLib.Inherited.IFrontBack is ambiguous, as C# finds it: base " +
            "interfaces that do not derive from one another declare ExternalLib.Inherited.IFront.Reach, " +
            "ExternalLib.Inherited.IBack.Reach. Ask for it through the interface that declares the one meant.",
            text);
    }

    // A constructor is looked for on the type alone, which the error says by naming the type alone:
    // IStartBoth's base interfaces have static constructors, which it does not inherit.
    [Theory]
    [InlineData("IOwnList", ".ctor")]
    [InlineData("IStartBoth", ".cctor")]
    public async Task Decompile_AConstructorATypeDoesNotHave_NamesTheTypeAlone(string typeName, string memberName)
    {
        var (isError, text) = await CallTool(_server.Client, "decompile", new()
        {
            ["assembly"] = _shapesPath,
            ["type_name"] = $"{Ns}.{typeName}",
            ["member_name"] = memberName,
        });
        Assert.True(isError);
        Assert.Equal($"Error: ArgumentException: Member '{memberName}' not found on {Ns}.{typeName}.", text);
    }

    private static async Task<string> CallToolText(McpClient client, string toolName, Dictionary<string, object?> arguments)
    {
        var (isError, text) = await CallTool(client, toolName, arguments);
        Assert.False(isError, $"Tool '{toolName}' returned an error: {text}");
        return text;
    }

    private static async Task<(bool IsError, string Text)> CallTool(
        McpClient client, string toolName, Dictionary<string, object?> arguments)
    {
        CallToolResult result = await client.CallToolAsync(toolName, arguments);
        return (result.IsError == true,
            string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text)));
    }
}
