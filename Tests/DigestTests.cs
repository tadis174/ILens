using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Tests;

/// <summary>
/// End-to-end tests for digest_types, which gives one SHA-256 per type over the text compare
/// judges, so that two builds give a type one digest exactly when compare reports it unchanged.
/// The twins BaseShift and BaseShift2 hold every kind of change compare tells apart, and
/// BaseShift.Digests the cases of the digest itself: a nested class that changes under a class
/// that does not, a class whose code differs only in the library it takes MovedLib.Point from,
/// MovedLib here and MovedLib2 in the twin, and a string that changes only in a part that reads
/// like a library's name.
/// </summary>
public sealed class DigestTests : IClassFixture<ILensServerFixture>
{
    private const string Digests = "BaseShift.Digests";
    private readonly ILensServerFixture _server;
    private readonly string _directory;

    public DigestTests(ILensServerFixture server)
    {
        _server = server;
        _directory = Path.GetDirectoryName(_server.AssemblyPath)!;
        foreach (var name in new[] { "BaseShift.dll", "BaseShift2.dll" })
        {
            var path = Path.Combine(_directory, name);
            if (!File.Exists(path))
                throw new FileNotFoundException(
                    $"Fixture not found: {path}. Tests/Fixtures/ is expected to land here via Tests.csproj's " +
                    "ProjectReference.");
        }
    }

    // Every type both twins define, written by ILens or not, differs in its digest exactly where
    // compare lists it as changed. A digest taken over the file's bytes, or over the decompiled
    // C#, would differ for types compare reports unchanged, as the renumbered generated names show.
    [Fact]
    public async Task EveryType_DigestsDiffer_ExactlyWhereCompareListsItChanged()
    {
        var names = (await TypeNames("BaseShift.dll")).Intersect(await TypeNames("BaseShift2.dll")).ToArray();
        var before = await DigestsOf("BaseShift.dll", names);
        var after = await DigestsOf("BaseShift2.dll", names);
        var compared = await CallToolText("compare", new()
        {
            ["assembly_a"] = Path.Combine(_directory, "BaseShift.dll"),
            ["assembly_b"] = Path.Combine(_directory, "BaseShift2.dll"),
            ["limit"] = 100000,
        });
        var changed = compared.Split('\n').Skip(1)
            .Where(line => line.StartsWith("~ "))
            .Select(line => line[2..line.IndexOf(" [", StringComparison.Ordinal)])
            .ToHashSet();

        Assert.True(changed.Count > 20, $"Expected the twins' many changed types, got:\n{compared}");
        var differing = names.Where(name => before[name] != after[name]).ToHashSet();
        Assert.Equal(changed.Order(StringComparer.Ordinal), differing.Order(StringComparer.Ordinal));
    }

    // UsesMovedPoint's IL names [MovedLib]MovedLib.Point in one twin and [MovedLib2]MovedLib.Point
    // in the other. Without the library left out, both compare and the digest would see a change.
    [Fact]
    public async Task LibraryMove_ReadsAsUnchanged()
    {
        var name = $"{Digests}.UsesMovedPoint";

        Assert.Equal((await DigestsOf("BaseShift.dll", name))[name], (await DigestsOf("BaseShift2.dll", name))[name]);
        var listed = (await CompareTwins(Digests)).Split('\n');
        Assert.Contains($"~ {Digests}.Quoted [bodies]", listed);
        Assert.DoesNotContain(listed, line => line.Contains(name));
    }

    // A string literal keeps its brackets: Quoted's text changes from [MovedLib]... to
    // [MovedLib2]..., which reads like a library's name before a type but is the code's own value.
    [Fact]
    public async Task BracketsInAString_StayPartOfTheCode()
    {
        var name = $"{Digests}.Quoted";

        Assert.NotEqual((await DigestsOf("BaseShift.dll", name))[name], (await DigestsOf("BaseShift2.dll", name))[name]);
        Assert.Contains($"~ {name} [bodies]", (await CompareTwins(Digests)).Split('\n'));
    }

    // Inner changes, Outer around it does not: each keeps a digest of its own.
    [Fact]
    public async Task NestedType_HasADigestOfItsOwn()
    {
        string outer = $"{Digests}.Outer", inner = $"{Digests}.Outer.Inner";
        var before = await DigestsOf("BaseShift.dll", outer, inner);
        var after = await DigestsOf("BaseShift2.dll", outer, inner);

        Assert.Equal(before[outer], after[outer]);
        Assert.NotEqual(before[inner], after[inner]);
    }

    // A name that finds no type and one that finds two get their reasons on lines of their own;
    // the type named beside them is still answered, and every line comes sorted by its name.
    [Fact]
    public async Task NameWithoutAType_GetsItsReason_AndTheOthersAreAnswered()
    {
        string text = await CallToolText("digest_types", new()
        {
            ["assembly"] = Path.Combine(_directory, "BaseShift.dll"),
            ["type_names"] = new[] { $"{Digests}.Unchanged", $"{Digests}.Missing", "Gauge" },
        });
        var lines = text.Split('\n');

        Assert.Equal("3 names, digest form 1:", lines[0]);
        Assert.Equal($"{Digests}.Missing: Type not found: {Digests}.Missing.", lines[1]);
        Assert.Matches(@"^BaseShift\.Digests\.Unchanged sha256:[0-9a-f]{64}$", lines[2]);
        Assert.StartsWith("Gauge: ", lines[3]);
        Assert.Contains("BaseShift.Fields.Gauge", lines[3]);
        Assert.Contains("BaseShift.Gauge", lines[3]);
        Assert.Equal(4, lines.Length);
    }

    // The digests of form 1, pinned. A new version of the disassembler or of the compiler the
    // fixtures are built with can change them without a change of the types' code; then the
    // form number in AssemblyComparer.DigestForm is raised, so that a client that stored the old
    // digests knows to take them again, and the new digests are pinned here.
    [Fact]
    public async Task FormOne_DigestsStayAsPinned()
    {
        string unchanged = $"{Digests}.Unchanged", outer = $"{Digests}.Outer", moved = $"{Digests}.UsesMovedPoint";
        string text = await CallToolText("digest_types", new()
        {
            ["assembly"] = Path.Combine(_directory, "BaseShift.dll"),
            ["type_names"] = new[] { unchanged, outer, moved },
        });

        Assert.Equal(
            "3 names, digest form 1:\n" +
            $"{outer} sha256:7c5dcaaf1ccc70079f7bf45b365b8567371fc543f7353457564a6fac43ef481d\n" +
            $"{unchanged} sha256:59a1e8437c576ff9f7bb51d0615c33207a7aaa52d3427770c4b85c411f51ffb7\n" +
            $"{moved} sha256:d6627b5c46e92db0dbc376fc6ac6712439362e61058cfa9079a911f0d2c14082",
            text);
    }

    // A digest reads a body that breaks off inside an instruction up to the break, so the answer
    // names each member whose code it read so, as methods where all of them are, and as members
    // where an accessor is among them.
    [Theory]
    [InlineData(false,
        "Not read: the code of 2 methods past where it breaks off inside an instruction: " +
        "BrokenBody.Shapes.Cut(), BrokenBody.Shapes.CutAddress()")]
    [InlineData(true,
        "Not read: the code of 3 members past where it breaks off inside an instruction: " +
        "BrokenBody.Shapes.Cut(), BrokenBody.Shapes.CutAddress(), BrokenBody.Shapes.Size")]
    public async Task CodeThatBreaksOff_IsNamedAfterTheDigests(bool cutGetter, string expected)
    {
        var path = BrokenBodyAssembly.Write(cutGetter: cutGetter);
        try
        {
            string text = await CallToolText("digest_types", new()
            {
                ["assembly"] = path,
                ["type_names"] = new[] { "BrokenBody.Shapes", "BrokenBody.User" },
            });
            var lines = text.Split('\n');

            Assert.Equal("2 names, digest form 1:", lines[0]);
            Assert.Matches(@"^BrokenBody\.Shapes sha256:[0-9a-f]{64}$", lines[1]);
            Assert.Matches(@"^BrokenBody\.User sha256:[0-9a-f]{64}$", lines[2]);
            Assert.Equal(expected, lines[3]);
            Assert.Equal(4, lines.Length);
        }
        finally
        {
            BrokenBodyAssembly.TryDelete(path);
        }
    }

    private async Task<string> CompareTwins(string @namespace) =>
        await CallToolText("compare", new()
        {
            ["assembly_a"] = Path.Combine(_directory, "BaseShift.dll"),
            ["assembly_b"] = Path.Combine(_directory, "BaseShift2.dll"),
            ["namespace"] = @namespace,
        });

    private async Task<string[]> TypeNames(string assembly)
    {
        string text = await CallToolText("find_types", new()
        {
            ["assembly"] = Path.Combine(_directory, assembly),
            ["accessibility"] = "all",
            ["limit"] = 100000,
        });
        return text.Split('\n').Skip(1).ToArray();
    }

    private async Task<Dictionary<string, string>> DigestsOf(string assembly, params string[] names)
    {
        string text = await CallToolText("digest_types", new()
        {
            ["assembly"] = Path.Combine(_directory, assembly),
            ["type_names"] = names,
        });
        return text.Split('\n').Skip(1)
            .Select(line => line.Split(" sha256:"))
            .ToDictionary(parts => parts[0], parts => Assert.Single(parts.Skip(1)));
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
