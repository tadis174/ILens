using ModelContextProtocol.Protocol;

namespace Tests;

/// <summary>
/// End-to-end tests for code that no compiler writes and that the passes over the method bodies
/// read past, on copies of fixtures that <see cref="UndecodableCodeAssembly"/> writes: an opcode
/// no version of .NET defines, which the field questions read as one without an operand, as every
/// other pass does, and a call naming a row the file lacks, which the Harmony list reads past as
/// naming nothing.
/// </summary>
public sealed class UndecodableCodeTests : IClassFixture<ILensServerFixture>
{
    private const string Holder = "FieldAccess.Holder";

    private readonly ILensServerFixture _server;
    private readonly string _directory;

    public UndecodableCodeTests(ILensServerFixture server)
    {
        _server = server;
        _directory = Path.GetDirectoryName(server.AssemblyPath)!;
    }

    // SetAndAddShared stores into Shared after the undefined opcode, so it stays a writer as in
    // the fixture. OverwriteNumber passes Number's address to Overwrite after it, and
    // SetAndAddShared passes Shared's to Interlocked.Increment; an address cannot be followed
    // through code whose instruction's effect is not known, so each method is listed as one that
    // takes the field's address.
    [Theory]
    [InlineData("Shared", "assigned_by",
        "2 writers of FieldAccess.Holder.Shared [declared]:\n" +
        "FieldAccess.Holder.AddShared() (may write: passes it by ref to System.Threading.Interlocked.Increment(ref int))\n" +
        "FieldAccess.Holder.SetAndAddShared()")]
    [InlineData("Shared", "read_by",
        "2 readers of FieldAccess.Holder.Shared [declared]:\n" +
        "FieldAccess.Holder.AddShared() (may read: passes it by ref to System.Threading.Interlocked.Increment(ref int))\n" +
        "FieldAccess.Holder.SetAndAddShared() (may read: takes its address)")]
    [InlineData("Number", "assigned_by",
        "5 writers of FieldAccess.Holder.Number [declared]:\n" +
        "FieldAccess.Holder.BumpNumber()\n" +
        "FieldAccess.Holder.FillNumber()\n" +
        "FieldAccess.Holder.OverwriteNumber() (may write: takes its address)\n" +
        "FieldAccess.Holder.ParseNumber(string) (may write: passes it by ref to System.Int32.TryParse(string, out int))\n" +
        "FieldAccess.Holder.SetThroughRefLocal(bool)")]
    public async Task TheFieldQuestions_ReadPastAnOpcodeNoVersionOfDotNetDefines(
        string fieldName, string kind, string expected)
    {
        var path = UndecodableCodeAssembly.UndefinedOpcodeCopy(
            Path.Combine(_directory, "FieldAccess.dll"), Holder, "SetAndAddShared", "OverwriteNumber");
        try
        {
            Assert.Equal(expected, await CallToolText("analyze", new()
            {
                ["assembly"] = path,
                ["type_name"] = Holder,
                ["member_name"] = fieldName,
                ["kind"] = kind,
            }));
        }
        finally
        {
            UndecodableCodeAssembly.TryDelete(path);
        }
    }

    // The static constructor makes its two field lookups after a call that names a row the
    // file lacks. The pass reads on past it, and the decompiler, which cannot read the
    // constructor, leaves both lookups' class and field unread, so each is listed with '?'.
    [Fact]
    public async Task TheHarmonyList_ListsTheLookupsAMethodMakesAfterACallThatNamesARowTheFileLacks()
    {
        var path = UndecodableCodeAssembly.MissingRowCopy(
            Path.Combine(_directory, "HarmonyMod.dll"), "HarmonyMod.FieldAccessPatch", ".cctor");
        try
        {
            string text = await CallToolText("find_harmony_dependencies", new()
            {
                ["assembly"] = path,
                ["limit"] = 1000,
            });
            Assert.Contains("\nField ? <- HarmonyMod.FieldAccessPatch..cctor [AccessToolsField] ×2\n", text);
        }
        finally
        {
            UndecodableCodeAssembly.TryDelete(path);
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
}
