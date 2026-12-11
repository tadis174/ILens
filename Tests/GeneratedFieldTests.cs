using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Tests;

/// <summary>
/// End-to-end tests for the fields a compiler adds beside the member they belong to, which count
/// as generated: the subscribers of an event, which C# keeps in a private field of the event's
/// name and VB in one named after the event with Event appended, VB's field for an
/// auto-implemented property, an event's subscribers in a field without [CompilerGenerated],
/// as the C# compiler before Roslyn wrote it, which <see cref="UnmarkedEventAssembly"/> writes,
/// the backing field of an auto-property, which C# names &lt;X&gt;k__BackingField and VB _X, as it
/// does a WithEvents variable's, and the field value__ every enum keeps its value in. list_members
/// and compare leave them out unless include_compiler_generated is set, uses names the event where
/// code reads or writes its subscribers and the property where code outside its accessors reads or
/// writes its backing field, used_by on a VB event lists the code that raises it, used_by, read_by
/// and assigned_by on a property list the code that reads or writes its backing field, and used_by
/// on an enum's underlying type names the enum where its field names that type. CallShapes.Gauge,
/// CallShapes.Events, CallShapes.Defaults' Pace and Blank, BaseShift's Sides, Kinds and Retyped,
/// BaseShift.Values' Width and Season, VbModules.Events, VbModules.BackingFields and
/// InterfaceShapes.BackingFields hold the cases.
/// </summary>
public sealed class GeneratedFieldTests : IClassFixture<ILensServerFixture>
{
    private readonly ILensServerFixture _server;
    private readonly string _callShapesPath;
    private readonly string _vbModulesPath;
    private readonly string _interfaceShapesPath;
    private readonly string _baseShiftPath;
    private readonly string _baseShift2Path;

    public GeneratedFieldTests(ILensServerFixture server)
    {
        _server = server;
        var directory = Path.GetDirectoryName(_server.AssemblyPath)!;
        _callShapesPath = Path.Combine(directory, "CallShapes.dll");
        _vbModulesPath = Path.Combine(directory, "VbModules.dll");
        _interfaceShapesPath = Path.Combine(directory, "InterfaceShapes.dll");
        _baseShiftPath = Path.Combine(directory, "BaseShift.dll");
        _baseShift2Path = Path.Combine(directory, "BaseShift2.dll");
        foreach (var path in new[] { _callShapesPath, _vbModulesPath, _interfaceShapesPath, _baseShiftPath, _baseShift2Path })
        {
            if (!File.Exists(path))
                throw new FileNotFoundException(
                    $"Fixture not found: {path}. Tests/Fixtures/ is expected to land here via Tests.csproj's " +
                    "ProjectReference.");
        }
    }

    [Fact]
    public async Task ListMembers_LeavesOutAnEventsSubscribers_UnlessGeneratedCodeIsIncluded()
    {
        var question = new Dictionary<string, object?>
        {
            ["assembly"] = _callShapesPath,
            ["type_name"] = "CallShapes.Gauge",
        };

        string all = await CallToolText("list_members", new(question) { ["accessibility"] = "all" });
        string generated = await CallToolText("list_members",
            new(question) { ["accessibility"] = "all", ["include_compiler_generated"] = true });
        string defaults = await CallToolText("list_members", question);
        string fields = await CallToolText("list_members", new(question) { ["kinds"] = new[] { "field" } });

        Assert.Equal(
            "7 members of public class CallShapes.Gauge:\n" +
            "3 methods:\n" +
            "  public Gauge()\n" +
            "  public int Doubled()\n" +
            "  public void Raise()\n" +
            "2 properties:\n" +
            "  public int Item[int slot] { get; set; }\n" +
            "  public int Level { get; set; }\n" +
            "1 field:\n" +
            "  private readonly int[] _slots\n" +
            "1 event:\n" +
            "  public event EventHandler Changed",
            all);
        Assert.Contains(
            "3 fields:\n" +
            "  private int <Level>k__BackingField\n" +
            "  private EventHandler Changed\n" +
            "  private readonly int[] _slots\n",
            generated);
        // The field the event's subscribers are kept in counts among the compiler-generated
        // members, beside the auto-property's backing field, not among the private ones the
        // defaults leave out; an empty answer names both counts.
        Assert.EndsWith("\nNot shown: 1 internal or private", defaults);
        Assert.Equal(
            "No members of public class CallShapes.Gauge\n" +
            "Not shown: 1 internal or private, 2 compiler-generated; include_compiler_generated with accessibility all lists them",
            fields);
    }

    [Fact]
    public async Task ListMembers_LeavesOutAStaticEventsSubscribers()
    {
        string text = await CallToolText("list_members", new()
        {
            ["assembly"] = _callShapesPath,
            ["type_name"] = "CallShapes.Events.Bulletin",
            ["accessibility"] = "all",
        });

        Assert.Equal(
            "3 members of public static class CallShapes.Events.Bulletin:\n" +
            "2 methods:\n" +
            "  public static void Announce()\n" +
            "  public static void Silence()\n" +
            "1 event:\n" +
            "  public static event EventHandler Announced",
            text);
    }

    [Fact]
    public async Task ListMembers_LeavesOutTheFieldsVisualBasicAdds_UnlessGeneratedCodeIsIncluded()
    {
        var question = new Dictionary<string, object?>
        {
            ["assembly"] = _vbModulesPath,
            ["type_name"] = "VbModules.Events.Bell",
            ["accessibility"] = "all",
        };

        string all = await CallToolText("list_members", question);
        string generated = await CallToolText("list_members", new(question) { ["include_compiler_generated"] = true });

        Assert.Equal(
            "4 members of public class VbModules.Events.Bell:\n" +
            "2 methods:\n" +
            "  public Bell()\n" +
            "  public void Ring()\n" +
            "1 property:\n" +
            "  public int Size { get; set; }\n" +
            "1 event:\n" +
            "  public event EventHandler Changed",
            all);
        Assert.Contains(
            "2 fields:\n" +
            "  private EventHandler ChangedEvent\n" +
            "  private int _Size\n",
            generated);
    }

    [Fact]
    public async Task AnEventsSubscribersWithoutTheMark_AreLeftOut_AndARaiseNamesTheEvent()
    {
        // No compiler today writes the field without [CompilerGenerated], so the assembly is
        // written here.
        var path = UnmarkedEventAssembly.Write();
        try
        {
            var question = new Dictionary<string, object?>
            {
                ["assembly"] = path,
                ["type_name"] = "Unmarked.Ticker",
                ["accessibility"] = "all",
            };

            string all = await CallToolText("list_members", question);
            string generated = await CallToolText("list_members", new(question) { ["include_compiler_generated"] = true });
            string uses = await CallToolText("analyze", new()
            {
                ["assembly"] = path,
                ["type_name"] = "Unmarked.Ticker",
                ["member_name"] = "Tick",
                ["kind"] = "uses",
            });
            string usedBy = await CallToolText("analyze", new()
            {
                ["assembly"] = path,
                ["type_name"] = "Unmarked.Ticker",
                ["member_name"] = "Ticked",
                ["kind"] = "used_by",
            });

            Assert.Equal(
                "3 members of public class Unmarked.Ticker:\n" +
                "2 methods:\n" +
                "  public Ticker()\n" +
                "  public void Tick()\n" +
                "1 event:\n" +
                "  public event EventHandler Ticked",
                all);
            Assert.Contains("1 field:\n  private EventHandler Ticked\n", generated);
            Assert.Equal(
                "3 symbols used by Unmarked.Ticker.Tick() [declared]:\n" +
                "System.EventArgs.Empty\n" +
                "System.EventHandler.Invoke(object, EventArgs)\n" +
                "Unmarked.Ticker.Ticked",
                uses);
            Assert.Equal(
                "1 user of Unmarked.Ticker.Ticked [declared] (via add_Ticked, remove_Ticked, the subscriber list):\n" +
                "Unmarked.Ticker.Tick()",
                usedBy);
        }
        finally
        {
            UnmarkedEventAssembly.TryDelete(path);
        }
    }

    [Fact]
    public async Task Compare_LeavesOutTheSubscribersOfAnEventOnlyOneBuildHas_UnlessGeneratedCodeIsIncluded()
    {
        var question = new Dictionary<string, object?>
        {
            ["assembly_a"] = _baseShiftPath,
            ["assembly_b"] = _baseShift2Path,
            ["type_name"] = "BaseShift.Sides.Panel",
        };

        string text = await CallToolText("compare", question);
        string generated = await CallToolText("compare", new(question) { ["include_compiler_generated"] = true });

        Assert.Equal(
            "6 member changes in BaseShift.Sides.Panel:\n" +
            "- public string Caption { get; set; }\n" +
            "- public event EventHandler Closed\n" +
            "~ public void Draw()\n" +
            "+ public int Item[int column] { get; }\n" +
            "+ public event EventHandler Resized\n" +
            "+ public string Title { get; set; }",
            text);
        Assert.Contains("- private EventHandler Closed\n", generated);
        Assert.Contains("+ private EventHandler Resized\n", generated);
    }

    [Theory]
    // A public field that becomes an event: the field goes and the event comes.
    [InlineData("BaseShift.Kinds.Till", "- public EventHandler Changed\n+ public event EventHandler Changed\n")]
    // An event that changes its type: the event as each build declares it.
    [InlineData("BaseShift.Retyped.Till", "+ public event Action Opened\n- public event EventHandler Opened\n")]
    public async Task Compare_ListsAnEventWithoutItsSubscribers(string typeName, string lines)
    {
        string text = await CallToolText("compare", new()
        {
            ["assembly_a"] = _baseShiftPath,
            ["assembly_b"] = _baseShift2Path,
            ["type_name"] = typeName,
        });

        // No line names the field that holds the event's subscribers.
        Assert.Contains(lines, text);
        Assert.DoesNotContain("private EventHandler", text);
        Assert.DoesNotContain("private Action", text);
    }

    // The field an enum keeps its value in is declared by no source and shown by no decompiled
    // code; its type is the underlying type the enum's heading names.
    [Fact]
    public async Task ListMembers_LeavesOutTheFieldAnEnumKeepsItsValueIn_UnlessGeneratedCodeIsIncluded()
    {
        var question = new Dictionary<string, object?>
        {
            ["assembly"] = _callShapesPath,
            ["type_name"] = "CallShapes.Defaults.Pace",
        };

        string text = await CallToolText("list_members", question);
        string generated = await CallToolText("list_members", new(question) { ["include_compiler_generated"] = true });

        Assert.Equal(
            "3 members of public enum CallShapes.Defaults.Pace:\n" +
            "3 fields:\n" +
            "  public const Pace Fast = 2\n" +
            "  public const Pace Slow = 1\n" +
            "  public const Pace Stop = 0",
            text);
        Assert.Equal(
            "4 members of public enum CallShapes.Defaults.Pace:\n" +
            "4 fields:\n" +
            "  public const Pace Fast = 2\n" +
            "  public const Pace Slow = 1\n" +
            "  public const Pace Stop = 0\n" +
            "  public int value__",
            generated);
    }

    // An enum without members holds that field alone, so its list is empty and says what it left out.
    [Fact]
    public async Task ListMembers_OnAnEnumWithoutMembers_CountsItsValueFieldAsGenerated()
    {
        string text = await CallToolText("list_members", new()
        {
            ["assembly"] = _callShapesPath,
            ["type_name"] = "CallShapes.Defaults.Blank",
        });

        Assert.Equal(
            "No members of public enum CallShapes.Defaults.Blank\n" +
            "Not shown: 1 compiler-generated; include_compiler_generated lists it",
            text);
    }

    // Width keeps its members and changes its underlying type, which its two headings show; the
    // field's two types are listed only with generated code.
    [Fact]
    public async Task Compare_ListsTheValueFieldOfAnEnumWhoseUnderlyingTypeChanges_OnlyWithGeneratedCode()
    {
        var question = new Dictionary<string, object?>
        {
            ["assembly_a"] = _baseShiftPath,
            ["assembly_b"] = _baseShift2Path,
            ["type_name"] = "BaseShift.Values.Width",
        };

        string text = await CallToolText("compare", question);
        string generated = await CallToolText("compare", new(question) { ["include_compiler_generated"] = true });

        const string declaration =
            "Declaration: public enum BaseShift.Values.Width : byte → public enum BaseShift.Values.Width : short";
        Assert.Equal($"No member changes in BaseShift.Values.Width\n{declaration}", text);
        Assert.Equal(
            "2 member changes in BaseShift.Values.Width:\n" +
            "- public byte value__\n" +
            "+ public short value__\n" +
            declaration,
            generated);
    }

    // The field names the underlying type, which the enum's declaration writes after its name,
    // so the enum is the user of that type.
    [Fact]
    public async Task UsedBy_OnAnEnumsUnderlyingType_NamesTheEnum()
    {
        string text = await CallToolText("analyze", new()
        {
            ["assembly"] = _baseShiftPath,
            ["type_name"] = "System.Byte",
            ["kind"] = "used_by",
        });

        Assert.Equal(
            "2 users of System.Byte:\n" +
            "BaseShift.Values.Prices..cctor()\n" +
            "BaseShift.Values.Width",
            text);
    }

    [Fact]
    public async Task Compare_OnAnEnumOnlyOneBuildHas_ListsItsConstantsAlone()
    {
        var question = new Dictionary<string, object?>
        {
            ["assembly_a"] = _baseShiftPath,
            ["assembly_b"] = _baseShift2Path,
            ["type_name"] = "BaseShift.Values.Season",
        };

        string text = await CallToolText("compare", question);
        string generated = await CallToolText("compare", new(question) { ["include_compiler_generated"] = true });

        Assert.Equal(
            "2 member changes in BaseShift.Values.Season, which only B has:\n" +
            "+ public const Season Autumn = 1\n" +
            "+ public const Season Spring = 0",
            text);
        Assert.Equal(
            "3 member changes in BaseShift.Values.Season, which only B has:\n" +
            "+ public const Season Autumn = 1\n" +
            "+ public const Season Spring = 0\n" +
            "+ public int value__",
            generated);
    }

    [Theory]
    [InlineData("CallShapes.Gauge", "Raise",
        "3 symbols used by CallShapes.Gauge.Raise() [declared]:\n" +
        "CallShapes.Gauge.Changed\n" +
        "System.EventArgs.Empty\n" +
        "System.EventHandler.Invoke(object, EventArgs)")]
    // The field is named with the class's type parameter, and so is the event.
    [InlineData("CallShapes.Events.Feed<>", "Post",
        "2 symbols used by CallShapes.Events.Feed<>.Post(T) [declared]:\n" +
        "CallShapes.Events.Feed<T>.Posted\n" +
        "System.Action<T>.Invoke(T)")]
    [InlineData("CallShapes.Events.Bulletin", "Announce",
        "3 symbols used by CallShapes.Events.Bulletin.Announce() [declared]:\n" +
        "CallShapes.Events.Bulletin.Announced\n" +
        "System.EventArgs.Empty\n" +
        "System.EventHandler.Invoke(object, EventArgs)")]
    // Clearing the subscribers writes the field, which is a use of the event as well.
    [InlineData("CallShapes.Events.Bulletin", "Silence",
        "1 symbol used by CallShapes.Events.Bulletin.Silence() [declared]:\n" +
        "CallShapes.Events.Bulletin.Announced")]
    public async Task Uses_NamesTheEventWhereCodeReadsOrWritesItsSubscribers(string typeName, string memberName, string expected)
    {
        string text = await CallToolText("analyze", new()
        {
            ["assembly"] = _callShapesPath,
            ["type_name"] = typeName,
            ["member_name"] = memberName,
            ["kind"] = "uses",
        });

        Assert.Equal(expected, text);
    }

    [Fact]
    public async Task OnAVisualBasicEvent_UsedByListsTheCodeThatRaisesIt_AndUsesNamesTheEvent()
    {
        string usedBy = await CallToolText("analyze", new()
        {
            ["assembly"] = _vbModulesPath,
            ["type_name"] = "VbModules.Events.Bell",
            ["member_name"] = "Changed",
            ["kind"] = "used_by",
        });
        string uses = await CallToolText("analyze", new()
        {
            ["assembly"] = _vbModulesPath,
            ["type_name"] = "VbModules.Events.Bell",
            ["member_name"] = "Ring",
            ["kind"] = "uses",
        });

        Assert.Equal(
            "2 users of VbModules.Events.Bell.Changed [declared] (via add_Changed, remove_Changed, the subscriber list):\n" +
            "VbModules.Events.Bell.Ring()\n" +
            "VbModules.Events.Listener.Attach(Bell)",
            usedBy);
        Assert.Equal(
            "3 symbols used by VbModules.Events.Bell.Ring() [declared]:\n" +
            "System.EventArgs.Empty\n" +
            "System.EventHandler.Invoke(object, EventArgs)\n" +
            "VbModules.Events.Bell.Changed",
            uses);
    }

    [Theory]
    [InlineData("vb", "VbModules.BackingFields.Counter", "Grow",
        "1 symbol used by VbModules.BackingFields.Counter.Grow() [declared]:\n" +
        "VbModules.BackingFields.Counter.Size")]
    [InlineData("vb", "VbModules.BackingFields.Counter", "Peek",
        "1 symbol used by VbModules.BackingFields.Counter.Peek() [declared]:\n" +
        "VbModules.BackingFields.Counter.Label")]
    // The constructor writes Label's field and sets Size's initial value through its setter.
    [InlineData("vb", "VbModules.BackingFields.Counter", ".ctor",
        "3 symbols used by VbModules.BackingFields.Counter..ctor() [declared]:\n" +
        "System.Object..ctor()\n" +
        "VbModules.BackingFields.Counter.Label\n" +
        "VbModules.BackingFields.Counter.set_Size(int)")]
    [InlineData("vb", "VbModules.BackingFields.Counter", "Reset",
        "1 symbol used by VbModules.BackingFields.Counter.Reset() [declared]:\n" +
        "VbModules.BackingFields.Counter.Total")]
    [InlineData("vb", "VbModules.BackingFields.Counter.Inner", "Bump",
        "1 symbol used by VbModules.BackingFields.Counter.Inner.Bump(Counter) [declared]:\n" +
        "VbModules.BackingFields.Counter.Size")]
    // The field is named with the class's type parameter, and so is the property.
    [InlineData("vb", "VbModules.BackingFields.Holder<>", "Clear",
        "1 symbol used by VbModules.BackingFields.Holder<>.Clear() [declared]:\n" +
        "VbModules.BackingFields.Holder<T>.Value")]
    [InlineData("vb", "VbModules.BackingFields.Ringer", "Drop",
        "1 symbol used by VbModules.BackingFields.Ringer.Drop() [declared]:\n" +
        "VbModules.BackingFields.Ringer.Bell")]
    // C# writes the property where a constructor sets a get-only one and where an initializer
    // sets one.
    [InlineData("cs", "InterfaceShapes.BackingFields.Box", ".ctor",
        "4 symbols used by InterfaceShapes.BackingFields.Box..ctor(string) [declared]:\n" +
        "InterfaceShapes.BackingFields.Box.Label\n" +
        "InterfaceShapes.BackingFields.Box.Size\n" +
        "InterfaceShapes.BackingFields.Box.set_Width(int)\n" +
        "System.Object..ctor()")]
    [InlineData("cs", "InterfaceShapes.BackingFields.Box", ".cctor",
        "1 symbol used by InterfaceShapes.BackingFields.Box..cctor() [declared]:\n" +
        "InterfaceShapes.BackingFields.Box.Count")]
    [InlineData("cs", "InterfaceShapes.BackingFields.Holder<>", ".ctor",
        "2 symbols used by InterfaceShapes.BackingFields.Holder<>..ctor(T) [declared]:\n" +
        "InterfaceShapes.BackingFields.Holder<T>.Value\n" +
        "System.Object..ctor()")]
    public async Task Uses_NamesThePropertyWhereCodeOutsideItsAccessorsReadsOrWritesItsBackingField(
        string language, string typeName, string memberName, string expected)
    {
        string text = await CallToolText("analyze", new()
        {
            ["assembly"] = language == "vb" ? _vbModulesPath : _interfaceShapesPath,
            ["type_name"] = typeName,
            ["member_name"] = memberName,
            ["kind"] = "uses",
        });

        Assert.Equal(expected, text);
    }

    [Fact]
    public async Task Uses_InsideAPropertysOwnAccessors_LeavesItsBackingFieldAGeneratedField()
    {
        var level = new Dictionary<string, object?>
        {
            ["assembly"] = _interfaceShapesPath,
            ["type_name"] = "InterfaceShapes.BackingFields.Box",
            ["member_name"] = "Level",
            ["kind"] = "uses",
        };

        string property = await CallToolText("analyze", level);
        string generated = await CallToolText("analyze", new(level) { ["include_compiler_generated"] = true });
        // Asked of the accessor itself, without the route that drops the property from its own answer.
        string getter = await CallToolText("analyze", new(level) { ["member_name"] = "get_Level" });
        // The lambda in Lazy's getter reads the field in a method of its own, one of the getter's parts.
        string lambda = await CallToolText("analyze", new(level) { ["member_name"] = "get_Lazy" });
        string visualBasic = await CallToolText("analyze", new()
        {
            ["assembly"] = _vbModulesPath,
            ["type_name"] = "VbModules.BackingFields.Counter",
            ["member_name"] = "Size",
            ["kind"] = "uses",
        });

        Assert.Equal(
            "No symbols used by InterfaceShapes.BackingFields.Box.Level [declared] (via get_Level, set_Level)\n" +
            "Not shown: 1 compiler-generated; include_compiler_generated lists it",
            property);
        Assert.Equal(
            "1 symbol used by InterfaceShapes.BackingFields.Box.Level [declared] (via get_Level, set_Level):\n" +
            "InterfaceShapes.BackingFields.Box.<Level>k__BackingField",
            generated);
        Assert.Equal(
            "No symbols used by InterfaceShapes.BackingFields.Box.get_Level() [declared]\n" +
            "Not shown: 1 compiler-generated; include_compiler_generated lists it",
            getter);
        Assert.Equal(
            "2 symbols used by InterfaceShapes.BackingFields.Box.get_Lazy() [declared]:\n" +
            "InterfaceShapes.BackingFields.Box.Compute(Func<int>)\n" +
            "System.Func<int>..ctor(object, nint)",
            lambda);

        // The lambda asked about by its own name, which the compiler numbers, keeps the field
        // as its getter does; a question about a generated method lists what is generated.
        string methods = await CallToolText("find_methods", new()
        {
            ["assembly"] = _interfaceShapesPath,
            ["type_name"] = "InterfaceShapes.BackingFields.Box",
            ["name_contains"] = "<get_Lazy>",
            ["accessibility"] = "all",
            ["include_compiler_generated"] = true,
        });
        string lambdaName = methods.Split('\n')[1].Split('(')[0]["InterfaceShapes.BackingFields.Box.".Length..];
        string lambdaAlone = await CallToolText("analyze", new(level) { ["member_name"] = lambdaName });
        Assert.Equal(
            $"1 symbol used by InterfaceShapes.BackingFields.Box.{lambdaName}() [declared]:\n" +
            "InterfaceShapes.BackingFields.Box.<Lazy>k__BackingField",
            lambdaAlone);
        Assert.Equal(
            "No symbols used by VbModules.BackingFields.Counter.Size [declared] (via get_Size, set_Size)\n" +
            "Not shown: 1 compiler-generated; include_compiler_generated lists it",
            visualBasic);
    }

    [Theory]
    [InlineData("vb", "VbModules.BackingFields.Counter", "Size", "used_by",
        "4 users of VbModules.BackingFields.Counter.Size [declared] (via get_Size, set_Size, the backing field):\n" +
        "VbModules.BackingFields.Counter..ctor()\n" +
        "VbModules.BackingFields.Counter.Grow()\n" +
        "VbModules.BackingFields.Counter.Inner.Bump(Counter)\n" +
        "VbModules.BackingFields.Counter.Read()")]
    [InlineData("vb", "VbModules.BackingFields.Counter", "Size", "read_by",
        "3 readers of VbModules.BackingFields.Counter.Size [declared] (via get_Size, the backing field):\n" +
        "VbModules.BackingFields.Counter.Grow()\n" +
        "VbModules.BackingFields.Counter.Inner.Bump(Counter)\n" +
        "VbModules.BackingFields.Counter.Read()")]
    [InlineData("vb", "VbModules.BackingFields.Counter", "Size", "assigned_by",
        "3 writers of VbModules.BackingFields.Counter.Size [declared] (via set_Size, the backing field):\n" +
        "VbModules.BackingFields.Counter..ctor()\n" +
        "VbModules.BackingFields.Counter.Grow()\n" +
        "VbModules.BackingFields.Counter.Inner.Bump(Counter)")]
    // Code that only passes the backing field on by reference to a method of another assembly is
    // marked as the field's own answers mark it, and who uses the property asks both of them.
    [InlineData("vb", "VbModules.BackingFields.Tally", "Count", "read_by",
        "2 readers of VbModules.BackingFields.Tally.Count [declared] (via get_Count, the backing field):\n" +
        "VbModules.BackingFields.Tally.Bump() (may read: passes it by ref to System.Threading.Interlocked.Increment(ref int))\n" +
        "VbModules.BackingFields.Tally.Read()")]
    [InlineData("vb", "VbModules.BackingFields.Tally", "Count", "assigned_by",
        "1 writer of VbModules.BackingFields.Tally.Count [declared] (via set_Count, the backing field):\n" +
        "VbModules.BackingFields.Tally.Bump() (may write: passes it by ref to System.Threading.Interlocked.Increment(ref int))")]
    [InlineData("vb", "VbModules.BackingFields.Tally", "Count", "used_by",
        "2 users of VbModules.BackingFields.Tally.Count [declared] (via get_Count, set_Count, the backing field):\n" +
        "VbModules.BackingFields.Tally.Bump() (may read or write: passes it by ref to System.Threading.Interlocked.Increment(ref int))\n" +
        "VbModules.BackingFields.Tally.Read()")]
    // A read-only property is set through its backing field, so who sets it is an answer.
    [InlineData("cs", "InterfaceShapes.BackingFields.Box", "Label", "assigned_by",
        "1 writer of InterfaceShapes.BackingFields.Box.Label [declared] (via the backing field):\n" +
        "InterfaceShapes.BackingFields.Box..ctor(string)")]
    [InlineData("cs", "InterfaceShapes.BackingFields.Box", "Label", "used_by",
        "2 users of InterfaceShapes.BackingFields.Box.Label [declared] (via get_Label, the backing field):\n" +
        "InterfaceShapes.BackingFields.Box..ctor(string)\n" +
        "InterfaceShapes.BackingFields.Box.Read()")]
    // The accessors read and write the field themselves, which is no use of the property by
    // other code.
    [InlineData("cs", "InterfaceShapes.BackingFields.Box", "Level", "used_by",
        "1 user of InterfaceShapes.BackingFields.Box.Level [declared] (via get_Level, set_Level, the backing field):\n" +
        "InterfaceShapes.BackingFields.Box.Read()")]
    [InlineData("cs", "InterfaceShapes.BackingFields.Box", "Sink", "assigned_by",
        "1 writer of InterfaceShapes.BackingFields.Box.Sink [declared] (via set_Sink, the backing field):\n" +
        "InterfaceShapes.BackingFields.Box.Drain()")]
    // No code sets a property without a setter through the interface member it implements, so
    // who sets it ends without the line that names that member; who uses it keeps the line.
    [InlineData("cs", "InterfaceShapes.BackingFields.Tagged", "Tag", "assigned_by",
        "1 writer of InterfaceShapes.BackingFields.Tagged.Tag [declared] (via the backing field):\n" +
        "InterfaceShapes.BackingFields.Tagged..ctor(string)")]
    [InlineData("cs", "InterfaceShapes.BackingFields.Tagged", "Tag", "used_by",
        "1 user of InterfaceShapes.BackingFields.Tagged.Tag [declared] (via get_Tag, the backing field):\n" +
        "InterfaceShapes.BackingFields.Tagged..ctor(string)\n" +
        "Implementation: code can call InterfaceShapes.BackingFields.ITagged.Tag instead; ask about that member for its uses.")]
    public async Task OnAProperty_TheQuestionsWhoUsesReadsOrWritesIt_ListTheCodeThatReadsOrWritesItsBackingField(
        string language, string typeName, string memberName, string kind, string expected)
    {
        string text = await CallToolText("analyze", new()
        {
            ["assembly"] = language == "vb" ? _vbModulesPath : _interfaceShapesPath,
            ["type_name"] = typeName,
            ["member_name"] = memberName,
            ["kind"] = kind,
        });

        Assert.Equal(expected, text);
    }

    // Who sets a read-only property without a backing field, and who reads a write-only one
    // whether or not it has one, since nothing outside the setter reads such a field.
    [Theory]
    [InlineData("Doubled", "assigned_by", "setter", "read-only")]
    [InlineData("Sink", "read_by", "getter", "write-only")]
    public async Task ReadOrAssign_OnAPropertyWithoutTheAccessor_IsAnError(
        string memberName, string kind, string role, string shape)
    {
        CallToolResult result = await _server.Client.CallToolAsync("analyze", new Dictionary<string, object?>
        {
            ["assembly"] = _interfaceShapesPath,
            ["type_name"] = "InterfaceShapes.BackingFields.Box",
            ["member_name"] = memberName,
            ["kind"] = kind,
        });
        string text = string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));

        Assert.True(result.IsError);
        Assert.Equal(
            $"Error: ArgumentException: Analysis kind '{kind}' on a property resolves to its {role}, and " +
            $"InterfaceShapes.BackingFields.Box.{memberName} is {shape}. Use kind 'used_by' for every call site of the property.",
            text);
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
}
