using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Tests;

/// <summary>
/// End-to-end tests for the code F# generates apart from the function it is written in: the
/// classes of a lambda, a closure, a sequence, task or object expression, which F# nests in a
/// module, in a class or in a file's startup class and names after a line, and the inner functions
/// it lifts out into methods. They count as generated, so the lists leave them out unless
/// include_compiler_generated is set; who uses something, and what a function uses, report their
/// code under the function; call_sites and search_code name the member the decompiled code shows
/// it in; and compare compares it as part of the function, with the lines in its names set aside.
/// A property whose value F# keeps in a field of its own, a module value, a member val, a record's
/// or a union case's field, is named for that field where code outside its accessors reads or
/// writes it.
/// FSharpCode holds a call in each shape, and FSharpCode2, which lands as Shifted\FSharpCode.dll,
/// the same code two lines lower with one lambda and one string changed and one function added.
/// FSharpProgram is a program of top-level code, which F# compiles into its entry point. The
/// FSharp.Core beside them holds the list whose case keeps its fields under properties of other
/// names than the ones its source writes.
/// </summary>
public sealed class FSharpCodeTests : IClassFixture<ILensServerFixture>
{
    private readonly ILensServerFixture _server;
    private readonly string _fsharpCodePath;
    private readonly string _shiftedPath;
    private readonly string _fsharpProgramPath;
    private readonly string _fsharpCorePath;

    public FSharpCodeTests(ILensServerFixture server)
    {
        _server = server;
        var directory = Path.GetDirectoryName(_server.AssemblyPath)!;
        _fsharpCodePath = Path.Combine(directory, "FSharpCode.dll");
        _shiftedPath = Path.Combine(directory, "Shifted", "FSharpCode.dll");
        _fsharpProgramPath = Path.Combine(directory, "FSharpProgram.dll");
        _fsharpCorePath = Path.Combine(directory, "FSharp.Core.dll");
        foreach (var path in new[] { _fsharpCodePath, _shiftedPath, _fsharpProgramPath, _fsharpCorePath })
        {
            if (!File.Exists(path))
                throw new FileNotFoundException(
                    $"Fixture not found: {path}. Tests/Fixtures/ is expected to land here via Tests.csproj's " +
                    "ProjectReference.");
        }
    }

    [Fact]
    public async Task FindTypes_LeavesOutTheClassesFSharpGenerates_ButNotTheStartupClasses()
    {
        var question = new Dictionary<string, object?> { ["assembly"] = _fsharpCodePath, ["accessibility"] = "all" };
        string all = await CallToolText("find_types", question);
        string generated = await CallToolText("find_types", new(question) { ["include_compiler_generated"] = true });
        string named = await CallToolText("find_types", new(question) { ["name_contains"] = "@" });

        // The startup classes hold the code written at a module's top level and stay.
        Assert.Equal(
            "16 types:\n" +
            "<StartupCode$FSharpCode>.$.NETStandard,Version=v2.0.AssemblyAttributes\n" +
            "<StartupCode$FSharpCode>.$Code\n" +
            "FSharpCode.Corners\n" +
            "FSharpCode.Delegates\n" +
            "FSharpCode.Gauge\n" +
            "FSharpCode.Generic\n" +
            "FSharpCode.Level\n" +
            "FSharpCode.Level.Between\n" +
            "FSharpCode.Level.Fixed\n" +
            "FSharpCode.Level.Tags\n" +
            "FSharpCode.Levels\n" +
            "FSharpCode.Meter\n" +
            "FSharpCode.Sample\n" +
            "FSharpCode.Samples\n" +
            "FSharpCode.Shapes\n" +
            "FSharpCode.Shapes.Widget",
            all);
        // The lambda of a class outside any module, nested in the file's startup class, the lambdas
        // of the module, of its class and of another lambda, and the sequence, task and object
        // expressions.
        foreach (var type in new[]
                 {
                     "<StartupCode$FSharpCode>.$Code.Read@82", "FSharpCode.Shapes.Scale@78",
                     "FSharpCode.Shapes.viaLambda@45", "FSharpCode.Shapes.viaNestedLambda@67-1",
                     "FSharpCode.Shapes.viaSequence@54", "FSharpCode.Shapes.viaTask@57",
                     "FSharpCode.Shapes.viaObjectExpression@63",
                 })
            Assert.Contains("\n" + type + "\n", generated + "\n");
        // Among them the debugger views of the union Level's two cases, Fixed@DebugTypeProxy and
        // Between@DebugTypeProxy.
        Assert.Equal("No types\nNot shown: 18 compiler-generated; include_compiler_generated lists them", named);
    }

    [Fact]
    public async Task FindMethods_LeavesOutAnInnerFunctionFSharpLiftedOut_UnlessGeneratedCodeIsIncluded()
    {
        var question = new Dictionary<string, object?>
        {
            ["assembly"] = _fsharpCodePath,
            ["type_name"] = "FSharpCode.Shapes",
            ["name_contains"] = "inner",
            ["accessibility"] = "all",
        };
        string defaults = await CallToolText("find_methods", question);
        string generated = await CallToolText("find_methods", new(question) { ["include_compiler_generated"] = true });

        Assert.Equal(
            "2 methods:\n" +
            "static FSharpCode.Shapes.inInnerFunction(int) → int\n" +
            "static FSharpCode.Shapes.viaInnerFunction(int, int) → int",
            defaults);
        Assert.Contains("\nstatic FSharpCode.Shapes.inner@51(int, int) → int\n", generated);
    }

    // The decompiler writes the lambda's code in a member of the lambda's class, so decompile
    // shows it after the function, as compare's C# view does.
    [Fact]
    public async Task Decompile_OfAFunction_ShowsTheCodeOfItsLambdaAfterIt()
    {
        Assert.Equal(
            "// FSharpCode.Shapes.viaLambda(FSharpList<int>) → FSharpList<int>\n" +
            "using Microsoft.FSharp.Collections;\n\n" +
            "public static FSharpList<int> viaLambda(FSharpList<int> xs)\n{\n" +
            "\treturn ListModule.Map(viaLambda@45.@_instance, xs);\n}\n\n" +
            "// Generated: FSharpCode.Shapes.viaLambda@45.Invoke(int)\n" +
            "public override int Invoke(int x)\n{\n\treturn inLambda(x);\n}\n",
            await CallToolText("decompile", new()
            {
                ["assembly"] = _fsharpCodePath, ["type_name"] = "FSharpCode.Shapes", ["member_name"] = "viaLambda",
            }));
    }

    // FSharpEvent's Publish getter returns an object expression, whose class F# writes apart from
    // the getter: decompile of the property shows that code after the declaration, as decompile
    // of the getter does, each part once.
    [Fact]
    public async Task Decompile_OfAProperty_ShowsTheCodeItsGetterHoldsApart()
    {
        var question = new Dictionary<string, object?>
        {
            ["assembly"] = _fsharpCorePath, ["type_name"] = "Microsoft.FSharp.Control.FSharpEvent<>",
        };
        string property = await CallToolText("decompile", new(question) { ["member_name"] = "Publish" });
        string getter = await CallToolText("decompile", new(question) { ["member_name"] = "get_Publish" });

        static string Parts(string code) => code[code.IndexOf("\n// Generated: ", StringComparison.Ordinal)..];
        Assert.Contains("\n// Generated: ", property);
        Assert.Equal(Parts(getter), Parts(property));
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(property, @"// Generated: .*\.ToString\(\)").Count);
    }

    // inPing and inPong are called in two inner functions written in a lambda that call each
    // other, which F# lifts out into methods of the module before the lambda's class, so that
    // each function is the other's first caller in the method table. inDelegate is called in a
    // delegate's lambda that captures nothing, whose class F# never creates: the function takes
    // the address of the class's static Invoke.
    [Theory]
    [InlineData("FSharpCode.Shapes", "inLambda", "FSharpCode.Shapes.viaLambda(FSharpList<int>)")]
    [InlineData("FSharpCode.Shapes", "inClosure", "FSharpCode.Shapes.viaClosure(FSharpList<int>, int)")]
    [InlineData("FSharpCode.Shapes", "inInnerFunction", "FSharpCode.Shapes.viaInnerFunction(int, int)")]
    [InlineData("FSharpCode.Shapes", "inSequence", "FSharpCode.Shapes.viaSequence(int)")]
    [InlineData("FSharpCode.Shapes", "inTask", "FSharpCode.Shapes.viaTask(int)")]
    [InlineData("FSharpCode.Shapes", "inObjectExpression", "FSharpCode.Shapes.viaObjectExpression()")]
    [InlineData("FSharpCode.Shapes", "inNestedLambda", "FSharpCode.Shapes.viaNestedLambda(FSharpList<FSharpList<int>>)")]
    [InlineData("FSharpCode.Shapes", "inWidgetLambda", "FSharpCode.Shapes.Widget.Scale(FSharpList<int>)")]
    [InlineData("FSharpCode.Shapes", "inGaugeLambda", "FSharpCode.Gauge.Read(FSharpList<int>)")]
    [InlineData("FSharpCode.Shapes", "inModuleValue", "<StartupCode$FSharpCode>.$Code..cctor()")]
    [InlineData("FSharpCode.Corners", "inPing", "FSharpCode.Corners.viaMutualInLambda(FSharpList<int>)")]
    [InlineData("FSharpCode.Corners", "inPong", "FSharpCode.Corners.viaMutualInLambda(FSharpList<int>)")]
    [InlineData("FSharpCode.Delegates", "inDelegate", "FSharpCode.Delegates.viaDelegate()")]
    public async Task UsedBy_ReportsAUseInCodeFSharpGenerated_UnderTheFunctionItIsWrittenIn(string type, string helper, string user)
    {
        string text = await CallToolText("analyze", new()
        {
            ["assembly"] = _fsharpCodePath,
            ["type_name"] = type,
            ["member_name"] = helper,
            ["kind"] = "used_by",
        });

        Assert.Equal($"1 user of {type}.{helper}(int) [declared]:\n{user}", text);
    }

    // F# writes the code of a generic inner function bound to typed locals into a specialized
    // class, which the Specialize<a> of the function's class creates, and copies the two
    // applications into the function, which so calls the helper itself as well. Listed with the
    // generated code, the specialized class's Invoke is still no user apart from the function.
    [Fact]
    public async Task UsedBy_ReportsTheCodeOfASpecializedClass_UnderTheFunction_WithGeneratedCodeListed()
    {
        string text = await CallToolText("analyze", new()
        {
            ["assembly"] = _fsharpCodePath,
            ["type_name"] = "FSharpCode.Generic",
            ["member_name"] = "inSpecialized",
            ["kind"] = "used_by",
            ["include_compiler_generated"] = true,
        });

        Assert.Equal(
            "1 user of FSharpCode.Generic.inSpecialized(int) [declared]:\nFSharpCode.Generic.viaSpecialized(int)", text);
    }

    // A program of top-level code without [<EntryPoint>]: F# compiles that code into main@, the
    // entry point it puts on the file's startup class, which holds code someone wrote, as a
    // library's static constructor does, though its name holds '@'.
    [Theory]
    [InlineData("inTopLevel")]
    [InlineData("inTopLevelLambda")]
    public async Task UsedBy_ReportsAProgramsTopLevelCode_UnderItsEntryPoint(string helper)
    {
        string text = await CallToolText("analyze", new()
        {
            ["assembly"] = _fsharpProgramPath,
            ["type_name"] = "Program",
            ["member_name"] = helper,
            ["kind"] = "used_by",
        });

        Assert.Equal($"1 user of Program.{helper}(int) [declared]:\n<StartupCode$FSharpProgram>.$Program.main@()", text);
    }

    [Fact]
    public async Task ListMembers_ListsAProgramsEntryPoint()
    {
        string text = await CallToolText("list_members", new()
        {
            ["assembly"] = _fsharpProgramPath,
            ["type_name"] = "<StartupCode$FSharpProgram>.$Program",
            ["accessibility"] = "all",
        });

        Assert.Equal(
            "1 member of internal static class <StartupCode$FSharpProgram>.$Program:\n1 method:\n  public static void main@()",
            text);
    }

    [Theory]
    [InlineData("FSharpCode.Shapes", "viaLambda", "FSharpCode.Shapes.inLambda(int)")]
    [InlineData("FSharpCode.Shapes", "viaInnerFunction", "FSharpCode.Shapes.inInnerFunction(int)")]
    [InlineData("FSharpCode.Shapes", "viaSequence", "FSharpCode.Shapes.inSequence(int)")]
    [InlineData("FSharpCode.Shapes", "viaObjectExpression", "FSharpCode.Shapes.inObjectExpression(int)")]
    [InlineData("FSharpCode.Shapes", "viaNestedLambda", "FSharpCode.Shapes.inNestedLambda(int)")]
    [InlineData("FSharpCode.Gauge", "Read", "FSharpCode.Shapes.inGaugeLambda(int)")]
    [InlineData("FSharpCode.Corners", "viaMutualInLambda", "FSharpCode.Corners.inPing(int)")]
    [InlineData("FSharpCode.Corners", "viaMutualInLambda", "FSharpCode.Corners.inPong(int)")]
    [InlineData("FSharpCode.Delegates", "viaDelegate", "FSharpCode.Delegates.inDelegate(int)")]
    public async Task Uses_ListsWhatTheCodeFSharpGeneratedForAFunctionUses(string type, string function, string used)
    {
        string text = await CallToolText("analyze", new()
        {
            ["assembly"] = _fsharpCodePath,
            ["type_name"] = type,
            ["member_name"] = function,
            ["kind"] = "uses",
        });

        Assert.Contains("\n" + used + "\n", text + "\n");
        // Neither the generated class's constructor nor its cached instance stands for that code.
        Assert.DoesNotContain("@", text);
    }

    // F# compiles a task { } into a state machine it starts in the function, as C# does an async
    // method, but names neither the machine nor its fields as C# does: the answer is what the
    // author wrote, without the builder, the awaiter and the catch that fails the task, as for C#.
    [Fact]
    public async Task Uses_OnAFunctionThatRunsATask_ListsWhatItsAuthorWrote()
    {
        var question = new Dictionary<string, object?>
        {
            ["assembly"] = _fsharpCodePath,
            ["type_name"] = "FSharpCode.Shapes",
            ["member_name"] = "viaTask",
            ["kind"] = "uses",
        };

        Assert.Equal(
            "2 symbols used by FSharpCode.Shapes.viaTask(int) [declared]:\n" +
            "FSharpCode.Shapes.inTask(int)\n" +
            "System.Threading.Tasks.Task.Delay(int)",
            await CallToolText("analyze", question));

        string[] all = (await CallToolText("analyze", new(question) { ["include_compiler_generated"] = true })).Split('\n');
        Assert.Contains("System.Runtime.CompilerServices.AsyncTaskMethodBuilder<int>.Start<viaTask@57>(ref viaTask@57)", all);
        Assert.Contains("System.Runtime.CompilerServices.TaskAwaiter.GetResult()", all);
        Assert.Contains("Microsoft.FSharp.Control.TaskStateMachineData<int>.MethodBuilder", all);
        Assert.Contains("System.Exception", all);
    }

    [Fact]
    public async Task Uses_OnAStartupClassesStaticConstructor_NamesTheModuleValueItInitializes()
    {
        string text = await CallToolText("analyze", new()
        {
            ["assembly"] = _fsharpCodePath,
            ["type_name"] = "<StartupCode$FSharpCode>.$Code",
            ["member_name"] = ".cctor",
            ["kind"] = "uses",
        });

        // The initializer stores into the startup class's field initialized@71, which the module
        // value's getter returns.
        Assert.Equal(
            "2 symbols used by <StartupCode$FSharpCode>.$Code..cctor() [declared]:\n" +
            "FSharpCode.Shapes.inModuleValue(int)\n" +
            "FSharpCode.Shapes.initialized",
            text);
    }

    [Fact]
    public async Task AssignedBy_OnAModuleValue_ListsTheStaticConstructorThatInitializesItsField()
    {
        string text = await CallToolText("analyze", new()
        {
            ["assembly"] = _fsharpCodePath,
            ["type_name"] = "FSharpCode.Shapes",
            ["member_name"] = "initialized",
            ["kind"] = "assigned_by",
        });

        // The module value has no setter, so without its field the question is the error on a
        // read-only property.
        Assert.Equal(
            "1 writer of FSharpCode.Shapes.initialized [declared] (via the backing field):\n" +
            "<StartupCode$FSharpCode>.$Code..cctor()",
            text);
    }

    [Theory]
    [InlineData(".ctor",
        "3 symbols used by FSharpCode.Meter..ctor() [declared]:\n" +
        "FSharpCode.Meter.Name\nFSharpCode.Meter.Reading\nSystem.Object..ctor()")]
    [InlineData("Scaled", "1 symbol used by FSharpCode.Meter.Scaled(int) [declared]:\nFSharpCode.Meter.Reading")]
    [InlineData("Reset", "1 symbol used by FSharpCode.Meter.Reset() [declared]:\nFSharpCode.Meter.Reading")]
    public async Task Uses_OnAClassesCode_NamesTheMemberValPropertiesWhoseFieldsItReadsAndSets(string member, string expected)
    {
        string text = await CallToolText("analyze", new()
        {
            ["assembly"] = _fsharpCodePath,
            ["type_name"] = "FSharpCode.Meter",
            ["member_name"] = member,
            ["kind"] = "uses",
        });

        // The class's constructor and members read and set the fields Reading@ and Name@, not the
        // properties' accessors.
        Assert.Equal(expected, text);
    }

    [Theory]
    [InlineData("assigned_by", "Reading",
        "2 writers of FSharpCode.Meter.Reading [declared] (via set_Reading, the backing field):\n" +
        "FSharpCode.Meter..ctor()\nFSharpCode.Meter.Reset()")]
    [InlineData("read_by", "Reading",
        "1 reader of FSharpCode.Meter.Reading [declared] (via get_Reading, the backing field):\n" +
        "FSharpCode.Meter.Scaled(int)")]
    [InlineData("assigned_by", "Name",
        "1 writer of FSharpCode.Meter.Name [declared] (via the backing field):\nFSharpCode.Meter..ctor()")]
    public async Task WhoSetsOrReadsAMemberVal_ListsTheCodeThatTouchesItsField(string kind, string property, string expected)
    {
        string text = await CallToolText("analyze", new()
        {
            ["assembly"] = _fsharpCodePath,
            ["type_name"] = "FSharpCode.Meter",
            ["member_name"] = property,
            ["kind"] = kind,
        });

        Assert.Equal(expected, text);
    }

    [Fact]
    public async Task ARecordsFieldThatAFunctionReads_IsNamedAsTheRecordsProperty()
    {
        var question = new Dictionary<string, object?> { ["assembly"] = _fsharpCodePath };
        string uses = await CallToolText("analyze",
            new(question) { ["type_name"] = "FSharpCode.Samples", ["member_name"] = "valueOf", ["kind"] = "uses" });
        string readers = await CallToolText("analyze",
            new(question) { ["type_name"] = "FSharpCode.Sample", ["member_name"] = "Value", ["kind"] = "read_by" });

        // F# reads a record's field Value@ itself, not through the property's getter.
        Assert.Equal("1 symbol used by FSharpCode.Samples.valueOf(Sample) [declared]:\nFSharpCode.Sample.Value", uses);
        Assert.Equal(
            "1 reader of FSharpCode.Sample.Value [declared] (via get_Value, the backing field):\n" +
            "FSharpCode.Samples.valueOf(Sample)",
            readers);
    }

    [Fact]
    public async Task Uses_OnAMatchOfAUnion_NamesTheCasesPropertiesWhoseFieldsItReads()
    {
        string text = await CallToolText("analyze", new()
        {
            ["assembly"] = _fsharpCodePath,
            ["type_name"] = "FSharpCode.Levels",
            ["member_name"] = "widthOf",
            ["kind"] = "uses",
        });

        // F# keeps the cases' fields in item, low and _high, and the match reads them there.
        Assert.Equal(
            "5 symbols used by FSharpCode.Levels.widthOf(Level) [declared]:\n" +
            "FSharpCode.Level.Between\n" +
            "FSharpCode.Level.Between.Low\n" +
            "FSharpCode.Level.Between.high\n" +
            "FSharpCode.Level.Fixed\n" +
            "FSharpCode.Level.Fixed.Item",
            text);
    }

    [Theory]
    [InlineData("FSharpCode.Level.Fixed", "Item")]
    [InlineData("FSharpCode.Level.Between", "Low")]
    [InlineData("FSharpCode.Level.Between", "high")]
    public async Task ReadBy_OnAUnionCasesProperty_ListsTheMatchThatReadsItsField(string caseType, string property)
    {
        string text = await CallToolText("analyze", new()
        {
            ["assembly"] = _fsharpCodePath,
            ["type_name"] = caseType,
            ["member_name"] = property,
            ["kind"] = "read_by",
        });

        Assert.Equal(
            $"1 reader of {caseType}.{property} [declared] (via get_{property}, the backing field):\n" +
            "FSharpCode.Levels.widthOf(Level)",
            text);
    }

    [Theory]
    [InlineData("TailOrNull", "Tail")]
    [InlineData("HeadOrDefault", "Head")]
    public async Task AListCasesField_IsNamedAsThePropertyWhoseGetterReturnsIt_NotAsTheOneItsSourceWrites(
        string caseProperty, string sourceProperty)
    {
        var question = new Dictionary<string, object?>
        {
            ["assembly"] = _fsharpCorePath,
            ["type_name"] = "Microsoft.FSharp.Collections.FSharpList<>",
        };
        string fieldReaders = await CallToolText("analyze",
            new(question) { ["member_name"] = caseProperty, ["kind"] = "read_by", ["limit"] = 0 });
        string sourceReaders = await CallToolText("analyze",
            new(question) { ["member_name"] = sourceProperty, ["kind"] = "read_by", ["limit"] = 0 });
        string uses = await CallToolText("analyze",
            new(question) { ["member_name"] = sourceProperty, ["kind"] = "uses" });

        // FSharp.Core's list keeps its case's fields in head and tail under the properties
        // HeadOrDefault and TailOrNull, whose getters return them, while its source writes Head and
        // Tail beside them, which throw on an empty list and read the fields themselves.
        Assert.Matches(
            $@"^\d+ readers of Microsoft\.FSharp\.Collections\.FSharpList<>\.{caseProperty} \[declared\] " +
            $@"\(via get_{caseProperty}, the backing field\):",
            fieldReaders);
        Assert.Matches(
            $@"^\d+ readers? of Microsoft\.FSharp\.Collections\.FSharpList<>\.{sourceProperty} \[declared\] " +
            $@"\(via get_{sourceProperty}\):",
            sourceReaders);
        Assert.Contains($"\nMicrosoft.FSharp.Collections.FSharpList<T>.{caseProperty}\n", uses + "\n");
    }

    [Fact]
    public async Task UsedBy_OnAModule_NamesTheMembersOfOtherTypesWhoseLambdasUseIt_AndNotItsOwnFunctions()
    {
        string text = await CallToolText("analyze", new()
        {
            ["assembly"] = _fsharpCodePath,
            ["type_name"] = "FSharpCode.Shapes",
            ["kind"] = "used_by",
        });

        // Gauge.Read's lambda F# nests in the file's startup class, Widget.Scale's in the module.
        Assert.Equal(
            "3 users of FSharpCode.Shapes:\n" +
            "<StartupCode$FSharpCode>.$Code..cctor()\n" +
            "FSharpCode.Gauge.Read(FSharpList<int>)\n" +
            "FSharpCode.Shapes.Widget.Scale(FSharpList<int>)",
            text);
    }

    // The class of an object expression implements the interface itself, so the answer names the
    // class, not the function, and lists it only with the generated code, as it lists the classes
    // C# generates for its iterators.
    [Fact]
    public async Task ImplementedBy_ListsAnObjectExpressionsClass_OnlyWithGeneratedCodeListed()
    {
        var question = new Dictionary<string, object?>
        {
            ["assembly"] = _fsharpCodePath,
            ["type_name"] = "System.IComparable",
            ["kind"] = "implemented_by",
        };
        string defaults = await CallToolText("analyze", question);
        string generated = await CallToolText("analyze", new(question) { ["include_compiler_generated"] = true });

        const string throughBase = "\nTypes deriving from a class in another assembly may also implement it through " +
            "that class; this assembly does not show which.";
        Assert.Equal(
            "No implementations of System.IComparable\n" +
            "Not shown: 1 compiler-generated; include_compiler_generated lists it" + throughBase,
            defaults);
        Assert.Equal("1 implementation of System.IComparable:\nFSharpCode.Shapes.viaObjectExpression@63" + throughBase, generated);
    }

    [Theory]
    [InlineData("inTask", "FSharpCode.Shapes.viaTask@57.MoveNext()", "inTask(n)")]
    [InlineData("inLambda", "FSharpCode.Shapes.viaLambda@45.Invoke(int)", "inLambda(x)")]
    [InlineData("inInnerFunction", "FSharpCode.Shapes.inner@51(int, int)", "inInnerFunction(x + y)")]
    [InlineData("inGaugeLambda", "<StartupCode$FSharpCode>.$Code.Read@82.Invoke(int)", "Shapes.inGaugeLambda(x * _.k)")]
    public async Task CallSites_ShowACallInCodeFSharpGenerated_UnderTheMemberTheDecompiledCodeShowsItIn(
        string helper, string caller, string call)
    {
        string text = await CallToolText("analyze", new()
        {
            ["assembly"] = _fsharpCodePath,
            ["type_name"] = "FSharpCode.Shapes",
            ["member_name"] = helper,
            ["kind"] = "call_sites",
        });

        Assert.Equal($"1 call to FSharpCode.Shapes.{helper}(int):\n{caller}\n  {call}", text);
    }

    [Fact]
    public async Task SearchCode_FindsALineOfATaskExpression_UnderTheStateMachinesMethod()
    {
        var question = new Dictionary<string, object?> { ["assembly"] = _fsharpCodePath, ["regex"] = "inTask[(]n" };
        string whole = await CallToolText("search_code", question);
        string named = await CallToolText("search_code", new(question) { ["type_name"] = "FSharpCode.Shapes.viaTask@57" });

        // The decompiler leaves the state machine out of the module's code without writing it
        // into the function, so the search decompiles it on its own.
        Assert.Equal(
            "1 line matching inTask[(]n:\n" +
            "FSharpCode.Shapes.viaTask@57.MoveNext()\n" +
            "  int result = inTask(n);",
            whole);
        Assert.Equal(
            "1 line matching inTask[(]n in FSharpCode.Shapes.viaTask@57:\n" +
            "FSharpCode.Shapes.viaTask@57.MoveNext()\n" +
            "  int result = inTask(n);",
            named);
    }

    [Fact]
    public async Task SearchCode_FindsALineOfALambda_UnderTheMethodOfItsClass()
    {
        string text = await CallToolText("search_code", new()
        {
            ["assembly"] = _fsharpCodePath,
            ["regex"] = "inLambda[(]x",
        });

        Assert.Equal(
            "1 line matching inLambda[(]x:\n" +
            "FSharpCode.Shapes.viaLambda@45.Invoke(int)\n" +
            "  return inLambda(x);",
            text);
    }

    // In a copy whose lambda's code breaks off after its call, the line on code not read names
    // the lambda as each answer names its code: the answers that show code by the member that
    // holds it, who uses something by the function.
    [Fact]
    public async Task TheLineOnCodeNotRead_NamesCodeFSharpGenerated_AsTheAnswerNamesIt()
    {
        var path = BrokenBodyAssembly.CutCopy(_fsharpCodePath, "FSharpCode.Shapes+viaLambda@45", "Invoke");
        try
        {
            var helper = new Dictionary<string, object?>
            {
                ["assembly"] = path,
                ["type_name"] = "FSharpCode.Shapes",
                ["member_name"] = "inLambda",
            };
            string lines = await CallToolText("search_code", new() { ["assembly"] = path, ["regex"] = "inLambda[(]x" });
            string calls = await CallToolText("analyze", new(helper) { ["kind"] = "call_sites" });
            string dependencies = await CallToolText("find_harmony_dependencies", new() { ["assembly"] = path });
            string users = await CallToolText("analyze", new(helper) { ["kind"] = "used_by" });

            const string notRead = "\nNot checked: the code of {0} past where it breaks off inside an instruction";
            var asShown = string.Format(notRead, "FSharpCode.Shapes.viaLambda@45.Invoke(int)");
            Assert.EndsWith(asShown, lines);
            Assert.EndsWith(asShown, calls);
            Assert.EndsWith(asShown, dependencies);
            Assert.EndsWith(string.Format(notRead, "FSharpCode.Shapes.viaLambda(FSharpList<int>)"), users);
        }
        finally
        {
            BrokenBodyAssembly.TryDelete(path);
        }
    }

    [Fact]
    public async Task Compare_SetsAsideTheLinesInFSharpsNames_AndShowsAChangedLambdaUnderItsFunction()
    {
        var question = new Dictionary<string, object?> { ["assembly_a"] = _fsharpCodePath, ["assembly_b"] = _shiftedPath };
        string assembly = await CallToolText("compare", question);
        string type = await CallToolText("compare", new(question) { ["type_name"] = "FSharpCode.Shapes" });
        string member = await CallToolText("compare",
            new(question) { ["type_name"] = "FSharpCode.Shapes", ["member_name"] = "viaChangedLambda" });
        string generic = await CallToolText("compare", new(question) { ["type_name"] = "FSharpCode.Generic" });

        // Every class and lifted function F# named after a line has another name in the second
        // build, and none of them is a change, also where the line follows a primed name or an
        // active pattern's bars, as in Corners. viaText's string "line@1", which reads like such
        // a name, is one. viaSpecialized's class is tag@119 in the first build and tag@121-1 in
        // the second, where F# numbers it beside viaRenumbering's, and is no change either.
        Assert.Equal("2 changed types:\n~ FSharpCode.Generic [members]\n~ FSharpCode.Shapes [bodies]", assembly);
        Assert.Equal(
            "1 member change in FSharpCode.Generic:\n" +
            "+ public static Tuple<FSharpList<Tuple<int, int>>, FSharpList<Tuple<string, int>>> viaRenumbering(int k)",
            generic);
        Assert.Equal(
            "2 member changes in FSharpCode.Shapes:\n" +
            "~ public static FSharpList<int> viaChangedLambda(FSharpList<int> xs)\n" +
            "~ public static string viaText()",
            type);
        Assert.Contains("\n-\treturn inChangedLambda(x);\n+\treturn inChangedLambda(x + 1);\n", member + "\n");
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
