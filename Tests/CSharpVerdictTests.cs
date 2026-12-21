using System.Reflection.Emit;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Tests;

/// <summary>
/// End-to-end tests for compare's reading of changed bodies in C#: the type list and the member
/// list mark il where the IL of a body differs and its C# reads alike, as after a rebuild by
/// another compiler, and say so where a build did not load a library the code uses, whose types
/// the decompiler writes as unknown. LostLibraryAssembly writes the builds of Shop.dll, with or
/// without the library Lantern.dll beside them, and BurstShapedAssembly a class whose code Burst
/// keeps in a copy.
/// </summary>
public sealed class CSharpVerdictTests : IClassFixture<ILensServerFixture>
{
    private readonly ILensServerFixture _server;

    public CSharpVerdictTests(ILensServerFixture server) => _server = server;

    // ldc.i4.s 2 and ldc.i4.2 load the same number, so both builds decompile Pick to
    // return Shade.Green.
    [Fact]
    public async Task ABodyWhoseIlAloneDiffers_IsMarkedIl_InTheTypeListAndTheMemberList()
    {
        var a = LostLibraryAssembly.Write(shortForm: true, withLibrary: true);
        var b = LostLibraryAssembly.Write(shortForm: false, withLibrary: true);
        try
        {
            Assert.Equal("1 changed type:\n~ Shop.Picker [il]", await Compare(a, b));
            Assert.Equal("1 member change in Shop.Picker:\n~ public static Shade Pick() [il]",
                await Compare(a, b, "Shop.Picker"));
        }
        finally
        {
            LostLibraryAssembly.TryDelete(a, b);
        }
    }

    // The C# of a method whose code Burst keeps in a copy is that copy's, which the method's
    // view shows, so the type list reads the copy as well.
    [Fact]
    public async Task ABurstCopyWhoseIlAloneDiffers_IsMarkedIl_AndOneWhoseCSharpDiffers_KeepsBodies()
    {
        var a = BurstShapedAssembly.Write("0000ABCD", BurstShapedAssembly.Returns(1));
        var alike = BurstShapedAssembly.Write("0000ABCD", (il, _) =>
        {
            il.Emit(OpCodes.Ldc_I4, 1);
            il.Emit(OpCodes.Ret);
        });
        var other = BurstShapedAssembly.Write("0000ABCD", BurstShapedAssembly.Returns(2));
        try
        {
            Assert.Equal("1 changed type:\n~ BurstShaped.Container [il]", await Compare(a, alike));
            Assert.Equal("1 changed type:\n~ BurstShaped.Container [bodies]", await Compare(a, other));
            Assert.Equal("1 member change in BurstShaped.Container:\n~ public static int Compute()",
                await Compare(a, other, "BurstShaped.Container"));
        }
        finally
        {
            BurstShapedAssembly.TryDelete(a, alike, other);
        }
    }

    // Without Lantern.dll beside A, A's Pick returns a number of a type the decompiler does not
    // know, so its C# differs from B's although the code returns the same value. The type keeps
    // bodies, and each list says which library A did not load; the method's view says it first.
    [Fact]
    public async Task ABuildThatLacksALibraryItsCodeUses_KeepsBodies_AndTheAnswersNameTheLibrary()
    {
        var a = LostLibraryAssembly.Write(shortForm: true, withLibrary: false);
        var b = LostLibraryAssembly.Write(shortForm: false, withLibrary: true);
        try
        {
            Assert.Equal(
                "1 changed type:\n~ Shop.Picker [bodies]\n" +
                "Not checked: whether 1 type marked bodies read alike in C#: ILens could not load a library " +
                "their code uses, whose types the decompiler writes as unknown; in A Lantern, Version=1.0.0.0",
                await Compare(a, b));
            Assert.Equal(
                "1 member change in Shop.Picker:\n~ public static Shade Pick()\n" +
                "Not checked: whether 1 member whose bodies changed read alike in C#: ILens could not load a " +
                "library their code uses, whose types the decompiler writes as unknown; in A Lantern, Version=1.0.0.0",
                await Compare(a, b, "Shop.Picker"));

            string method = await Compare(a, b, "Shop.Picker", "Pick");
            Assert.StartsWith(
                "// Not checked: A's C# where it uses Lantern, Version=1.0.0.0, which ILens could not load: " +
                "the decompiler writes its types as unknown, so the two bodies can read differently where " +
                "the code does not\n",
                method);
            Assert.Contains("+\treturn Shade.Green;", method);
        }
        finally
        {
            LostLibraryAssembly.TryDelete(a, b);
        }
    }

    // With a time limit of nothing the C# check reads no body, so the type keeps bodies, the member
    // its plain line, and each list ends with the line on what it did not read.
    [Fact]
    public async Task WhenTheCallsTimeRunsOut_TheTypesNotRead_KeepBodies_AndTheListSaysFromWhichOn()
    {
        var a = LostLibraryAssembly.Write(shortForm: true, withLibrary: true);
        var b = LostLibraryAssembly.Write(shortForm: false, withLibrary: true);
        try
        {
            await using var client = await ILensServerFixture.ConnectAsync(new StdioClientTransport(new StdioClientTransportOptions
            {
                Name = "ILens-compare-limit",
                Command = ILensServerFixture.ResolveILensExecutable(),
                Arguments = ["--allow-root", AppContext.BaseDirectory, "--max-search-seconds", "0"],
            }));
            Assert.Equal(
                "1 changed type:\n~ Shop.Picker [bodies]\n" +
                "Not checked: whether the changed bodies read alike in C# for 1 type from Shop.Picker on, " +
                "which keep the mark of a change; the call's time ran out, and a call with a namespace or a " +
                "smaller limit reads fewer",
                await Compare(client, a, b));
            Assert.Equal(
                "1 member change in Shop.Picker:\n~ public static Shade Pick()\n" +
                "Not checked: whether the changed bodies read alike in C# for 1 member from Pick on, " +
                "which keep the mark of a change; the call's time ran out, and a call with a smaller limit " +
                "reads fewer",
                await Compare(client, a, b, "Shop.Picker"));
        }
        finally
        {
            LostLibraryAssembly.TryDelete(a, b);
        }
    }

    private Task<string> Compare(string a, string b, string? typeName = null, string? memberName = null) =>
        Compare(_server.Client, a, b, typeName, memberName);

    private static async Task<string> Compare(McpClient client, string a, string b,
        string? typeName = null, string? memberName = null)
    {
        var arguments = new Dictionary<string, object?> { ["assembly_a"] = a, ["assembly_b"] = b };
        if (typeName is not null) arguments["type_name"] = typeName;
        if (memberName is not null) arguments["member_name"] = memberName;
        CallToolResult result = await client.CallToolAsync("compare", arguments);
        string text = string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));
        Assert.False(result.IsError == true, text);
        return text;
    }
}
