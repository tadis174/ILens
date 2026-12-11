using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Tests;

/// <summary>
/// End-to-end tests for the keyword analyze writes on a parameter passed by reference when
/// asked what a method uses. <c>ExternalUser.Keywords.Clerk.Count</c> calls three methods of
/// <c>ExternalLib.Vault</c>, which between them take a parameter with each keyword. A call
/// says only that a parameter is passed by reference, so the keyword is known where the server
/// finds ExternalLib, whose DLL lands only in the References folder of the test output: the
/// second server has that folder as an allow-root, and the shared server does not search it.
/// Calls.dll (<see cref="SameNameCallsAssembly"/>) holds the shapes where a class's library is
/// missing and the type system takes a class of the same name from elsewhere.
/// </summary>
public sealed class ByReferenceUseTests
    : IClassFixture<ILensServerFixture>, IClassFixture<ReferencesServerFixture>
{
    private const string Header = "3 symbols used by ExternalUser.Keywords.Clerk.Count(Vault) [declared]:\n";

    private const string Declared = Header +
        "ExternalLib.Vault.Peek(ref readonly int)\n" +
        "ExternalLib.Vault.TryTake(int, out string)\n" +
        "ExternalLib.Vault.Weigh(in int, ref int)";

    private const string Undeclared = Header +
        "ExternalLib.Vault.Peek(ref int)\n" +
        "ExternalLib.Vault.TryTake(int, ref string)\n" +
        "ExternalLib.Vault.Weigh(ref int, ref int)\n" +
        "Not checked: whether ref on a method of ExternalLib.Vault is out, in or ref readonly; ";

    private readonly ILensServerFixture _shared;
    private readonly ReferencesServerFixture _references;
    private readonly string _testOutput;

    public ByReferenceUseTests(ILensServerFixture shared, ReferencesServerFixture references)
    {
        _shared = shared;
        _references = references;
        _testOutput = Path.GetDirectoryName(shared.AssemblyPath)!;
    }

    [Fact]
    public async Task Uses_WritesTheKeywordTheMethodDeclares_WhenItsLibraryLiesInAnotherAllowRoot()
    {
        Assert.Equal(Declared, await Uses(_references.Client, Path.Combine(_testOutput, "ExternalUser.dll")));
    }

    [Fact]
    public async Task Uses_WritesTheKeywordTheMethodDeclares_WhenItsLibraryLiesBesideTheAssembly()
    {
        string root = NewFolder();
        File.Copy(Path.Combine(_testOutput, "ExternalUser.dll"), Path.Combine(root, "ExternalUser.dll"));
        File.Copy(Path.Combine(_testOutput, "References", "ExternalLib.dll"), Path.Combine(root, "ExternalLib.dll"));
        try
        {
            await using var client = await StartServer("ILens-keywords-beside", root);
            Assert.Equal(Declared, await Uses(client, Path.Combine(root, "ExternalUser.dll")));
        }
        finally
        {
            await ILensServerFixture.DeleteWhenReleased(root);
        }
    }

    // The call's signature says by reference and no more, so every such parameter is written
    // ref, and the answer says which library would have said the keyword.
    [Fact]
    public async Task Uses_WritesRefAndSaysSo_WhenTheLibraryLiesInNoAllowRoot()
    {
        Assert.Equal(
            Undeclared + "ILens could not load ExternalLib, Version=1.0.0.0",
            await Uses(_shared.Client, Path.Combine(_testOutput, "ExternalUser.dll")));
    }

    // The mark of a field question names the method a field is passed to as uses names it: with
    // the keyword its declaration has where its library is read, and otherwise with ref and the
    // line that says which library would have said the keyword.
    [Fact]
    public async Task WhoWritesAField_NamesTheMethodItIsPassedTo_AsUsesNamesIt()
    {
        var path = Path.Combine(_testOutput, "ExternalUser.dll");
        const string Header = "1 writer of ExternalUser.Keywords.Clerk._taken [declared]:\n" +
            "ExternalUser.Keywords.Clerk.TakeFirst() (may write: passes it by ref to ExternalLib.Vault.TryTake(";
        Assert.Equal(
            Header + "int, out string))",
            await Analyze(_references.Client, path, "_taken", "ExternalUser.Keywords.Clerk", "assigned_by"));
        Assert.Equal(
            Header + "int, ref string))\n" +
            "Not checked: whether ref on a method of ExternalLib.Vault is out, in or ref readonly; " +
            "ILens could not load ExternalLib, Version=1.0.0.0",
            await Analyze(_shared.Client, path, "_taken", "ExternalUser.Keywords.Clerk", "assigned_by"));
    }

    // A lambda's mark stands on the line of the method the lambda is written in, and the answer
    // ends with the line on keywords for it as for the method's own mark. Where that method also
    // stores into the field, its line has no mark, and the answer ends with no such line.
    [Fact]
    public async Task WhoWritesAField_EndsWithTheLineOnKeywords_ForTheMarksItShows()
    {
        var path = Path.Combine(_testOutput, "ExternalUser.dll");
        Assert.Equal(
            "1 writer of ExternalUser.Keywords.Clerk._later [declared]:\n" +
            "ExternalUser.Keywords.Clerk.TakeLater() (may write: passes it by ref to ExternalLib.Vault.TryTake(int, ref string))\n" +
            "Not checked: whether ref on a method of ExternalLib.Vault is out, in or ref readonly; " +
            "ILens could not load ExternalLib, Version=1.0.0.0",
            await Analyze(_shared.Client, path, "_later", "ExternalUser.Keywords.Clerk", "assigned_by"));
        Assert.Equal(
            "1 writer of ExternalUser.Keywords.Clerk._both [declared]:\nExternalUser.Keywords.Clerk.TakeBoth()",
            await Analyze(_shared.Client, path, "_both", "ExternalUser.Keywords.Clerk", "assigned_by",
                includeCompilerGenerated: true));
    }

    // An event's answer marks a method that passes its subscriber list by reference as a field's
    // answer does, and ends the same way where the method's library was not read.
    [Fact]
    public async Task WhoUsesAnEvent_EndsWithTheLineOnKeywords_ForTheMarkOfItsSubscriberList()
    {
        var path = Path.Combine(_testOutput, "ExternalUser.dll");
        const string Answer = "1 user of ExternalUser.Keywords.Clerk.Changed [declared] " +
            "(via add_Changed, remove_Changed, the subscriber list):\n" +
            "ExternalUser.Keywords.Clerk.Quiet() (may read or write: passes it by ref to " +
            "ExternalLib.Vault.Silence(ref EventHandler))";
        Assert.Equal(Answer, await Analyze(_references.Client, path, "Changed", "ExternalUser.Keywords.Clerk", "used_by"));
        Assert.Equal(
            Answer + "\nNot checked: whether ref on a method of ExternalLib.Vault is out, in or ref readonly; " +
            "ILens could not load ExternalLib, Version=1.0.0.0",
            await Analyze(_shared.Client, path, "Changed", "ExternalUser.Keywords.Clerk", "used_by"));
    }

    // What a property uses is asked of its accessors, and the answer ends the same way.
    [Fact]
    public async Task Uses_OnAProperty_SaysSoAsWell()
    {
        Assert.Equal(
            "2 symbols used by ExternalUser.Keywords.Clerk.First [declared] (via get_First):\n" +
            "ExternalLib.Vault.TryTake(int, ref string)\n" +
            "ExternalUser.Keywords.Clerk._vault\n" +
            "Not checked: whether ref on a method of ExternalLib.Vault is out, in or ref readonly; " +
            "ILens could not load ExternalLib, Version=1.0.0.0",
            await Uses(_shared.Client, Path.Combine(_testOutput, "ExternalUser.dll"), "First"));
    }

    // A library of another version: the class is there and the methods called are not.
    [Fact]
    public async Task Uses_WritesRefAndSaysSo_WhenTheLibraryFoundDoesNotDeclareTheMethod()
    {
        string root = NewFolder();
        File.Copy(Path.Combine(_testOutput, "ExternalUser.dll"), Path.Combine(root, "ExternalUser.dll"));
        EmptyVaultAssembly.Write(root);
        try
        {
            await using var client = await StartServer("ILens-keywords-other-version", root);
            Assert.Equal(
                Undeclared + "ExternalLib.Vault as loaded declares no such method",
                await Uses(client, Path.Combine(root, "ExternalUser.dll")));
        }
        finally
        {
            await ILensServerFixture.DeleteWhenReleased(root);
        }
    }

    // The type system resolves the class of a library it did not find into a loaded class of the
    // same name, so each method's line goes by the library its call names: one class of LibA, as
    // loaded without Fill, and one of LibB, which is not found. Twice calls a Fill of LibB, whose
    // row a match by the method's name alone would lend to this method's Fill.
    [Fact]
    public async Task Uses_GivesEachOfTwoClassesOfOneNameItsOwnReason()
    {
        Assert.Equal(
            "2 symbols used by Calls.User.Both(ref int) [declared]:\n" +
            "Shared.Box.Fill(ref int)\n" +
            "Shared.Box.Take(ref int)\n" +
            BoxLine + "ILens could not load LibB, Version=1.0.0.0\n" +
            BoxLine + "Shared.Box as loaded declares no such method",
            await UsesOfCalls("Both", withFill: false));
    }

    // With Fill in LibA, only Take's keyword is unknown, and its class is LibB's, not LibA's.
    [Fact]
    public async Task Uses_NamesTheLibraryNotFound_WhenAnotherLibraryHasAClassOfTheSameName()
    {
        Assert.Equal(
            "2 symbols used by Calls.User.Both(ref int) [declared]:\n" +
            "Shared.Box.Fill(out int)\n" +
            "Shared.Box.Take(ref int)\n" +
            BoxLine + "ILens could not load LibB, Version=1.0.0.0",
            await UsesOfCalls("Both", withFill: true));
    }

    // Beside an empty core library no library defines Unsafe, and the decompiler adds a stand-in
    // for it, which is no library that was read.
    [Fact]
    public async Task Uses_NamesTheLibraryNotFound_ForAClassTheDecompilerStandsIn()
    {
        Assert.Equal(
            "1 symbol used by Calls.User.Add(ref int) [declared]:\n" +
            "System.Runtime.CompilerServices.Unsafe.Add<int>(ref int, int)\n" +
            "Not checked: whether ref on a method of System.Runtime.CompilerServices.Unsafe is out, in or " +
            "ref readonly; ILens could not load Missing, Version=1.0.0.0",
            await UsesOfCalls("Add", withFill: null));
    }

    // Twice calls Fill through LibA, as loaded without it, and through LibB, which is not found,
    // and the type system puts both calls on LibA's class: each call gets its own library's line.
    [Fact]
    public async Task Uses_GivesEachCallOfOneMethodTheReasonOfItsOwnLibrary()
    {
        Assert.Equal(
            "1 symbol used by Calls.User.Twice(ref int) [declared]:\n" +
            "Shared.Box.Fill(ref int)\n" +
            BoxLine + "ILens could not load LibB, Version=1.0.0.0\n" +
            BoxLine + "Shared.Box as loaded declares no such method",
            await UsesOfCalls("Twice", withFill: false));
    }

    // With Fill in LibA, the type system finds LibA's Fill for both of Twice's calls, but only the
    // call through LibA was read from it: the call through LibB, which is not found, is known from
    // its signature alone.
    [Fact]
    public async Task Uses_WritesRefForTheCallThroughALibraryNotFound_WhenAnotherLibraryDeclaresTheMethod()
    {
        Assert.Equal(
            "2 symbols used by Calls.User.Twice(ref int) [declared]:\n" +
            "Shared.Box.Fill(out int)\n" +
            "Shared.Box.Fill(ref int)\n" +
            BoxLine + "ILens could not load LibB, Version=1.0.0.0",
            await UsesOfCalls("Twice", withFill: true));
    }

    // TakeTwice calls Take through LibB and through LibC, neither of which is found, and no library
    // defines Shared.Box: one line names both, and not LibA, which only other methods name.
    [Fact]
    public async Task Uses_NamesTheLibrariesOfItsOwnCallsOnOneLine()
    {
        Assert.Equal(
            "1 symbol used by Calls.User.TakeTwice(ref int) [declared]:\n" +
            "Shared.Box.Take(ref int)\n" +
            BoxLine + "ILens could not load LibB, Version=1.0.0.0 or LibC, Version=1.0.0.0",
            await UsesOfCalls("TakeTwice", withFill: null));
    }

    // The header of an answer about another assembly's member writes ref as well, and its line
    // gives the reason of each library the member's rows name.
    [Fact]
    public async Task UsedBy_GivesTheReasonOfEachLibraryTheMembersRowsName()
    {
        Assert.Equal(
            "2 users of Shared.Box.Fill(ref int):\n" +
            "Calls.User.Both(ref int)\n" +
            "Calls.User.Twice(ref int)\n" +
            BoxLine + "ILens could not load LibB, Version=1.0.0.0\n" +
            BoxLine + "Shared.Box as loaded declares no such method",
            await AskOfCalls(withFill: false,
                (client, assembly) => Analyze(client, assembly, "Fill", "Shared.Box", "used_by")));
    }

    // With Fill in LibA, the member's first row, through LibA, was read from its declaration and
    // its row through LibB was not, so the header writes ref, and only LibB gives a reason.
    [Fact]
    public async Task UsedBy_WritesRef_WhenARowOfTheMemberNamesALibraryNotFound()
    {
        Assert.Equal(
            "2 users of Shared.Box.Fill(ref int):\n" +
            "Calls.User.Both(ref int)\n" +
            "Calls.User.Twice(ref int)\n" +
            BoxLine + "ILens could not load LibB, Version=1.0.0.0",
            await AskOfCalls(withFill: true,
                (client, assembly) => Analyze(client, assembly, "Fill", "Shared.Box", "used_by")));
    }

    // Decompiled code writes the keyword it could not read as ref, and says so in a line under the
    // code, as uses does; the code of a member and of the whole class alike.
    [Theory]
    [InlineData("Count")]
    [InlineData("First")]
    [InlineData(null)]
    public async Task Decompile_EndsWithTheLineOnKeywords_WhenTheLibraryIsNotFound(string? member)
    {
        string code = await Decompile(_shared.Client, Path.Combine(_testOutput, "ExternalUser.dll"),
            "ExternalUser.Keywords.Clerk", member);

        Assert.Contains("TryTake(", code);
        Assert.EndsWith("}\n" + CodeVaultLine + "ILens could not load ExternalLib, Version=1.0.0.0\n", code);
    }

    [Fact]
    public async Task Decompile_HasNoLineOnKeywords_WhenTheLibraryIsFound()
    {
        string code = await Decompile(_references.Client, Path.Combine(_testOutput, "ExternalUser.dll"),
            "ExternalUser.Keywords.Clerk", "Count");

        Assert.Contains("vault.TryTake(1, out ", code);
        Assert.DoesNotContain("Not checked", code);
    }

    // The decompiler writes the call through LibB with the keyword of LibA's Fill, which the code
    // alone does not show; the line names LibB, as uses does.
    [Fact]
    public async Task Decompile_NamesTheLibraryNotFound_WhenAnotherLibraryDeclaresTheMethod()
    {
        Assert.Equal(
            "// Calls.User.Twice(ref int) → void\nusing Shared;\n\n" +
            "public static void Twice(ref int P_0)\n{\n\tBox.Fill(out P_0);\n\tBox.Fill(out P_0);\n}\n" +
            "// " + CodeBoxLine + "ILens could not load LibB, Version=1.0.0.0\n",
            await AskOfCalls(withFill: true, (client, assembly) => Decompile(client, assembly, "Calls.User", "Twice")));
    }

    // A search ends with the line where a matching line passes an argument by reference, and
    // without it where none does.
    [Fact]
    public async Task SearchCode_EndsWithTheLineOnKeywords_OnlyWhereALineShowsAKeyword()
    {
        string assembly = Path.Combine(_testOutput, "ExternalUser.dll");
        string taking = await SearchCode(_shared.Client, assembly, "TryTake", "ExternalUser.Keywords.Clerk");
        string field = await SearchCode(_shared.Client, assembly, "_vault = ", "ExternalUser.Keywords.Clerk");

        Assert.EndsWith("\n" + CodeVaultLine["// ".Length..] + "ILens could not load ExternalLib, Version=1.0.0.0", taking);
        Assert.Equal(
            "1 line matching _vault =  in ExternalUser.Keywords.Clerk:\n" +
            "ExternalUser.Keywords.Clerk._vault\n  private readonly Vault _vault = new Vault();",
            field);
    }

    private const string CodeVaultLine =
        "// Not checked: whether the keyword of an argument passed by reference to a method of " +
        "ExternalLib.Vault is the one it declares; ";

    private const string CodeBoxLine =
        "Not checked: whether the keyword of an argument passed by reference to a method of " +
        "Shared.Box is the one it declares; ";

    private static async Task<string> Decompile(McpClient client, string assembly, string type, string? member)
    {
        var arguments = new Dictionary<string, object?> { ["assembly"] = assembly, ["type_name"] = type };
        if (member is not null)
            arguments["member_name"] = member;
        return await Text(client, "decompile", arguments);
    }

    private static Task<string> SearchCode(McpClient client, string assembly, string regex, string type) =>
        Text(client, "search_code", new() { ["assembly"] = assembly, ["regex"] = regex, ["type_name"] = type });

    private static async Task<string> Text(McpClient client, string tool, Dictionary<string, object?> arguments)
    {
        CallToolResult result = await client.CallToolAsync(tool, arguments);
        string text = string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));
        Assert.True(result.IsError != true, $"{tool} returned an error: {text}");
        return text;
    }

    private const string BoxLine = "Not checked: whether ref on a method of Shared.Box is out, in or ref readonly; ";

    /// <summary>What <paramref name="member"/> of Calls.User uses, as <see cref="AskOfCalls"/> asks it.</summary>
    private static Task<string> UsesOfCalls(string member, bool? withFill) =>
        AskOfCalls(withFill, (client, assembly) => Uses(client, assembly, member, "Calls.User"));

    /// <summary>
    /// The answer of <paramref name="ask"/> on Calls.dll (<see cref="SameNameCallsAssembly"/>),
    /// with LibA beside it, with Fill or without, or with an empty core library instead where
    /// <paramref name="withFill"/> is null.
    /// </summary>
    private static async Task<string> AskOfCalls(bool? withFill, Func<McpClient, string, Task<string>> ask)
    {
        string root = NewFolder();
        string assembly = SameNameCallsAssembly.Write(root);
        if (withFill is { } fill)
            SameNameCallsAssembly.WriteLibA(root, fill);
        else
            EmptyCoreAssembly.Write(root);
        try
        {
            await using var client = await StartServer("ILens-keywords-same-name", root);
            return await ask(client, assembly);
        }
        finally
        {
            await ILensServerFixture.DeleteWhenReleased(root);
        }
    }

    private static string NewFolder() =>
        Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), "ILens-keywords-" + Guid.NewGuid().ToString("N"))).FullName;

    private static async Task<McpClient> StartServer(string name, string root) =>
        await ILensServerFixture.ConnectAsync(new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = name,
            Command = ILensServerFixture.ResolveILensExecutable(),
            Arguments = ["--allow-root", root],
        }));

    /// <summary>
    /// What <paramref name="member"/> of <paramref name="type"/> uses, by default of
    /// <c>Clerk</c> in the ExternalUser at <paramref name="assembly"/>.
    /// </summary>
    internal static Task<string> Uses(McpClient client, string assembly, string member = "Count",
        string type = "ExternalUser.Keywords.Clerk") =>
        Analyze(client, assembly, member, type, "uses");

    /// <summary>
    /// The answer of analyze of <paramref name="kind"/> on <paramref name="member"/> of
    /// <paramref name="type"/>, which must be no error.
    /// </summary>
    private static async Task<string> Analyze(McpClient client, string assembly, string member, string type,
        string kind, bool includeCompilerGenerated = false)
    {
        var arguments = new Dictionary<string, object?>
        {
            ["assembly"] = assembly,
            ["type_name"] = type,
            ["member_name"] = member,
            ["kind"] = kind,
        };
        if (includeCompilerGenerated)
            arguments["include_compiler_generated"] = true;
        CallToolResult result = await client.CallToolAsync("analyze", arguments);
        string text = string.Join(
            "\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));
        Assert.True(result.IsError != true, $"analyze returned an error: {text}");
        return text;
    }
}
