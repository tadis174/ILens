using ModelContextProtocol.Protocol;

namespace Tests;

/// <summary>
/// End-to-end tests for answers about an assembly whose code names an array of rank 0, which
/// <see cref="ZeroRankAssembly"/> writes: in the signature of a member reference, and as the type
/// specification that is the class of an array's constructor and Get. The decompiler's type
/// system reads such an array as one of rank 1, a type the row does not name, so ILens reads it
/// as a row that cannot be decoded, and every pass over the method bodies takes such a row as
/// naming no method it can resolve and reads on. The runtime finds no method for such a reference
/// and rejects such an array as a bad image, so the code names nothing there that could run; the
/// answers that list what code names still name the reference's member, Grid.Fill, with (?) for
/// the parameters they cannot read, and no parameter hint picks it. A declaration whose own
/// signature names such an array is listed with '?' for that type, and a question about it is an
/// error; the answers that show code end with a line naming the methods whose code or
/// declaration names one.
/// </summary>
public sealed class ZeroRankTests : IClassFixture<ILensServerFixture>
{
    private readonly ILensServerFixture _server;

    public ZeroRankTests(ILensServerFixture server)
    {
        _server = server;
    }

    // Fill and Get share their names with the methods the rows of rank 0 name, so each row of
    // that name is resolved to see whether it names them, and one that cannot be decoded names
    // neither.
    [Theory]
    [InlineData("Fill", "used_by", "1 user of ZeroRank.User.Fill(int) [declared]:\nZeroRank.User.Pour()")]
    [InlineData("Fill", "call_sites", "1 call to ZeroRank.User.Fill(int):\nZeroRank.User.Pour()\n  Fill(1)")]
    [InlineData("Get", "used_by", "1 user of ZeroRank.User.Get(int) [declared]:\nZeroRank.User.Peek()")]
    [InlineData("Get", "call_sites", "1 call to ZeroRank.User.Get(int):\nZeroRank.User.Peek()\n  Get(1)")]
    public async Task AMethodNamedLikeOneThatARowOfRankZeroNames_IsAnsweredWithoutThatRow(
        string memberName, string kind, string expected)
    {
        var path = ZeroRankAssembly.Write();
        try
        {
            Assert.Equal(expected, await CallToolText("analyze", new()
            {
                ["assembly"] = path,
                ["type_name"] = "ZeroRank.User",
                ["member_name"] = memberName,
                ["kind"] = kind,
            }));
        }
        finally
        {
            ZeroRankAssembly.TryDelete(path);
        }
    }

    // Use calls Fill through the reference of rank 0, and Make the array's constructor and Get,
    // whose class is the specification of rank 0; both call Helper as well. The reference names
    // Fill of the class Grid, which uses names with (?) for the parameters it cannot read; the
    // specification names no class.
    [Theory]
    [InlineData("Use", "2 symbols used by ZeroRank.User.Use() [declared]:\nZeroRank.Grid.Fill(?)\nZeroRank.User.Helper()")]
    [InlineData("Make", "1 symbol used by ZeroRank.User.Make() [declared]:\nZeroRank.User.Helper()")]
    public async Task WhatAMethodUses_NamesARowOfRankZeroWithoutItsParameters_WhereItsClassCanBeRead(
        string memberName, string expected)
    {
        var path = ZeroRankAssembly.Write();
        try
        {
            Assert.Equal(
                expected,
                await CallToolText("analyze", new()
                {
                    ["assembly"] = path,
                    ["type_name"] = "ZeroRank.User",
                    ["member_name"] = memberName,
                    ["kind"] = "uses",
                }));
        }
        finally
        {
            ZeroRankAssembly.TryDelete(path);
        }
    }

    // The type system resolves a reference of rank 0 to the declared member whose signature it
    // reads alike once it clamps the rank: Scatter's to Spread, which takes an array of rank 1,
    // and Store's to Put of Box<int>, whose specialization rebuilds the array without the rank
    // the row gives. Pair's reference takes a tuple that holds such an array. Each is a row that
    // cannot be decoded, so uses writes it with (?) and Spread gains no user or call from it.
    [Theory]
    [InlineData("ZeroRank.User", "Scatter", "uses", "1 symbol used by ZeroRank.User.Scatter() [declared]:\nZeroRank.User.Spread(?)")]
    [InlineData("ZeroRank.User", "Store", "uses", "1 symbol used by ZeroRank.User.Store() [declared]:\nZeroRank.Box<>.Put(?)")]
    [InlineData("ZeroRank.User", "Pair", "uses", "1 symbol used by ZeroRank.User.Pair() [declared]:\nZeroRank.Grid.Twin(?)")]
    [InlineData("ZeroRank.User", "Spread", "used_by", "No users of ZeroRank.User.Spread(int[]) [declared]")]
    [InlineData("ZeroRank.User", "Spread", "call_sites", "No calls to ZeroRank.User.Spread(int[])")]
    public async Task AReferenceOfRankZeroThatTheTypeSystemMatchesToADeclaredMember_NamesNoneOfIt(
        string typeName, string memberName, string kind, string expected)
    {
        var path = ZeroRankAssembly.Write();
        try
        {
            Assert.Equal(expected, await CallToolText("analyze", new()
            {
                ["assembly"] = path,
                ["type_name"] = typeName,
                ["member_name"] = memberName,
                ["kind"] = kind,
            }));
        }
        finally
        {
            ZeroRankAssembly.TryDelete(path);
        }
    }

    // Grid lies in a library the test does not write, so the assembly's references are all that
    // name its Fill: the reference whose signature cannot be read, which used_by writes with (?)
    // for its parameters, as uses does. No hint of parameters fits a list that cannot be read,
    // so each answers that no overload matches.
    [Fact]
    public async Task WhoUsesAMethodNamedThroughARowOfRankZero_WritesItWithoutItsParameters()
    {
        var path = ZeroRankAssembly.Write();
        try
        {
            var arguments = new Dictionary<string, object?>
            {
                ["assembly"] = path,
                ["type_name"] = "ZeroRank.Grid",
                ["member_name"] = "Fill",
                ["kind"] = "used_by",
            };
            Assert.Equal(
                "1 user of ZeroRank.Grid.Fill(?):\nZeroRank.User.Use()\n" +
                RouteLines.NotChecked("Fill", "ILens could not load ZeroRankLib, Version=1.0.0.0"),
                await CallToolText("analyze", arguments));
            foreach (var count in new[] { 0, 1 })
                Assert.Equal(
                    $"Error: ArgumentException: No overload of 'Fill' on ZeroRank.Grid matches {count} parameter(s). " +
                    "Available: ZeroRank.Grid.Fill(?).",
                    await CallToolError("analyze", new(arguments) { ["parameter_count"] = count }));
        }
        finally
        {
            ZeroRankAssembly.TryDelete(path);
        }
    }

    // The decompiler reads an array of rank 0 as one of rank 1 and writes the code it decompiles
    // as it reads it: with a comment that names the rank where the code names the array's type,
    // and without one where it only calls the array's constructor, which it writes from the
    // constructor's parameters. The code is the decompiler's; the line after it names the method,
    // since Make's code alone does not show that its array is not one of two dimensions.
    [Theory]
    [InlineData("Use",
        "// ZeroRank.User.Use() → void\npublic static void Use()\n{\n" +
        "\tGrid.Fill((int[]/*invalid array rank: 0, clamped to 1*/)null);\n\tHelper();\n}\n" +
        "// Not checked: ZeroRank.User.Use() names an array of a rank the runtime refuses, written with the nearest rank it takes\n")]
    [InlineData("Make",
        "// ZeroRank.User.Make() → int\npublic static int Make()\n{\n" +
        "\tHelper();\n\treturn (new int[2, 2])[0, 0];\n}\n" +
        "// Not checked: ZeroRank.User.Make() names an array of a rank the runtime refuses, written with the nearest rank it takes\n")]
    public async Task DecompilingAMethodWhoseCodeNamesARowOfRankZero_WritesTheCodeAsTheDecompilerReadsIt(
        string memberName, string expected)
    {
        var path = ZeroRankAssembly.Write();
        try
        {
            Assert.Equal(expected, await CallToolText("decompile", new()
            {
                ["assembly"] = path,
                ["type_name"] = "ZeroRank.User",
                ["member_name"] = memberName,
            }));
        }
        finally
        {
            ZeroRankAssembly.TryDelete(path);
        }
    }

    // A search reads the code of every method of its scope, and ends with the line on those whose
    // code or declaration names an array of rank 0, as decompile does: Pour and Peek name none.
    [Fact]
    public async Task SearchingCodeThatNamesARowOfRankZero_EndsWithTheLineNamingItsMethods()
    {
        var path = ZeroRankAssembly.Write();
        try
        {
            Assert.Equal(
                "1 line matching new int:\nZeroRank.User.Make()\n  return (new int[2, 2])[0, 0];\n" +
                "Not checked: 6 methods name an array of a rank the runtime refuses, written with the nearest rank it takes: " +
                "ZeroRank.Box<>.Put(?), ZeroRank.User.Make(), ZeroRank.User.Pair(), ZeroRank.User.Scatter(), " +
                "ZeroRank.User.Store() and 1 more",
                await CallToolText("search_code", new() { ["assembly"] = path, ["regex"] = "new int" }));
        }
        finally
        {
            ZeroRankAssembly.TryDelete(path);
        }
    }

    // Put's own declaration takes an array of rank 0 of the class's type parameter, which the
    // type system reads as one of rank 1. A list writes that parameter as '?' and no type pattern
    // fits it, while a question about Put itself is an error: Store calls it through a row that
    // cannot be decoded either, so who uses it would answer that nothing does.
    [Theory]
    [InlineData("list_members", null, null, "1 member of public static class ZeroRank.Box<T>:\n1 method:\n  public static void Put(? items)")]
    [InlineData("find_methods", null, null, "1 method:\nstatic ZeroRank.Box<>.Put(?) → void")]
    [InlineData("find_methods", "parameter_types", "T[]", "No methods")]
    public async Task AListOfMembers_WritesAnArrayOfRankZeroInADeclarationAsUnread(
        string toolName, string filter, string value, string expected)
    {
        var path = ZeroRankAssembly.Write();
        try
        {
            var arguments = new Dictionary<string, object?> { ["assembly"] = path };
            if (filter is null)
                arguments["type_name"] = "ZeroRank.Box`1";
            else
                arguments[filter] = new[] { value };
            Assert.Equal(expected, await CallToolText(toolName, arguments));
        }
        finally
        {
            ZeroRankAssembly.TryDelete(path);
        }
    }

    // IntBox inherits Put specialized for int, whose array the type system rebuilt as one of rank
    // 1 without the rank the row gives; the definition's row still shows it, so the inherited Put
    // is written with '?' as well, and a hint of int[] fits it no more than one of T[] fits Put.
    [Fact]
    public async Task AMemberInheritedThroughAConstructedType_IsWrittenAndHintedAsItsDefinition()
    {
        var path = ZeroRankAssembly.Write();
        try
        {
            Assert.Equal(
                "1 member of public class ZeroRank.IntBox : Box<int>:\n1 method:\n  public static void Put(? items)  [from ZeroRank.Box<>]",
                await CallToolText("list_members", new()
                {
                    ["assembly"] = path,
                    ["type_name"] = "ZeroRank.IntBox",
                    ["include_inherited"] = true,
                }));
            Assert.Equal(
                "Error: ArgumentException: No overload of 'Put' on ZeroRank.IntBox matches parameter types (int[]). " +
                "Available: ZeroRank.Box<>.Put(?).",
                await CallToolError("decompile", new()
                {
                    ["assembly"] = path,
                    ["type_name"] = "ZeroRank.IntBox",
                    ["member_name"] = "Put",
                    ["parameter_types"] = new[] { "int[]" },
                }));
        }
        finally
        {
            ZeroRankAssembly.TryDelete(path);
        }
    }

    [Theory]
    [InlineData("decompile", null)]
    [InlineData("analyze", "used_by")]
    [InlineData("analyze", "call_sites")]
    [InlineData("compare", null)]
    public async Task AQuestionAboutAMemberWhoseDeclarationNamesAnArrayOfRankZero_IsAnError(string toolName, string kind)
    {
        var path = ZeroRankAssembly.Write();
        try
        {
            var arguments = new Dictionary<string, object?>
            {
                ["type_name"] = "ZeroRank.Box`1",
                ["member_name"] = "Put",
            };
            if (toolName == "compare")
            {
                arguments["assembly_a"] = path;
                arguments["assembly_b"] = path;
            }
            else
            {
                arguments["assembly"] = path;
            }
            if (kind is not null)
                arguments["kind"] = kind;
            Assert.Equal(
                "Error: ArgumentException: ZeroRank.Box<>.Put(?) cannot be read: its declaration names an array of a rank the runtime refuses.",
                await CallToolError(toolName, arguments));
        }
        finally
        {
            ZeroRankAssembly.TryDelete(path);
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
