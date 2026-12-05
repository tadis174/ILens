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
        string kind)
    {
        CallToolResult result = await client.CallToolAsync("analyze", new Dictionary<string, object?>
        {
            ["assembly"] = assembly,
            ["type_name"] = type,
            ["member_name"] = member,
            ["kind"] = kind,
        });
        string text = string.Join(
            "\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));
        Assert.True(result.IsError != true, $"analyze returned an error: {text}");
        return text;
    }
}
