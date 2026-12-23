using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.CSharp.Syntax;
using ICSharpCode.Decompiler.CSharp.Transforms;

namespace ILens;

/// <summary>
/// A step of every decompiler ILens builds, which shortens the report the decompiler writes into
/// a member it could not decompile to one comment: its first line, with the type and message of
/// the error that stopped it, the message joined into one line, <c>// ILSpy could not decompile this member:
/// System.BadImageFormatException: Read out of bounds.</c> The decompiler
/// writes about forty lines there, a request to report the error and the error's stack trace,
/// which the caller pays for and cannot act on, and whose frames differ between two runs of one
/// build once the runtime has optimized the decompiler's code, so that a comparison of two builds
/// reads the answer as changed.
/// </summary>
/// <remarks>
/// Library behavior, read in ICSharpCode.Decompiler 11.3.0.10298: DecompileBody catches the
/// error, adds it to Errors and writes GetErrorCommentLines as the comments of an empty statement
/// that is the member's whole body, a headline that GetErrorHeadline ends, two lines asking for a
/// report and the error's ToString() line by line; the steps run after it. With
/// DecompileMemberBodies off, which no decompiler of ILens sets, it writes the report as the
/// declaration's leading comments instead, which this step leaves as they are. The case:
/// Decompile_ShortensTheReportOfAMemberTheDecompilerCannotDecompile in DecompileFailureTests, an
/// async method in an assembly with a native entry point.
/// </remarks>
internal sealed class DecompileFailures(CSharpDecompiler decompiler) : IAstTransform
{
    private const string Opening = " ILSpy could not decompile this member";

    /// <summary>
    /// Whether <paramref name="code"/>, decompiled code, holds the line this step writes for a
    /// member the decompiler could not decompile, so that two such members do not read as alike
    /// code when they failed alike.
    /// </summary>
    public static bool HoldsFailure(string code) => code.Contains("//" + Opening, StringComparison.Ordinal);

    /// <summary>How many of the decompiler's errors the step had seen when it last ran.</summary>
    private int _errorsSeen;

    public void Run(AstNode rootNode, TransformContext context)
    {
        // The decompiler adds an error for every member it writes a report into, before its steps
        // run, so a run that finds no new error has no report to shorten.
        var errors = decompiler.Errors;
        if (errors.Count == _errorsSeen)
            return;
        _errorsSeen = errors.Count;

        foreach (var holder in rootNode.DescendantsAndSelf.OfType<EmptyStatement>().ToList())
        {
            var trivia = holder.TrailingTrivia.OfType<Comment>().ToList();
            var headline = trivia.FirstOrDefault(comment => comment.Content.StartsWith(Opening, StringComparison.Ordinal));
            if (headline is null)
                continue;
            var error = errors.LastOrDefault(e => headline.Content == Opening + ": " + CSharpDecompiler.GetErrorHeadline(e));
            if (error is null)
                continue;
            var report = ReportLines(error);
            foreach (var line in trivia.Where(c => c != headline && report.Contains(c.Content)))
                line.Remove();

            // The error the decompiler wrapped, as its own headline names it.
            var cause = error.InnerException ?? error;
            var message = string.Join(" ", cause.Message.Split('\n',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            headline.Content = message.Length == 0
                ? $"{Opening}: {cause.GetType().FullName}"
                : $"{Opening}: {cause.GetType().FullName}: {message}";
        }
    }

    /// <summary>
    /// The comments the decompiler writes for <paramref name="error"/> after its headline, each
    /// with the space it puts before the text.
    /// </summary>
    private static HashSet<string> ReportLines(DecompilerException error)
    {
        var lines = new HashSet<string>(StringComparer.Ordinal)
        {
            " Please report the exception below,",
            " along with the assembly it came from, at https://github.com/icsharpcode/ILSpy/issues/new",
        };
        foreach (var line in error.ToString().Split('\n'))
            lines.Add(" " + line.TrimEnd('\r'));
        return lines;
    }
}
