using System.Text.RegularExpressions;

namespace ILens;

/// <summary>
/// Replaces the numbers a compiler gives generated names by position, so that a method whose
/// code did not change compares equal after a method added before it shifted them. Roslyn
/// numbers the code it generates for a lambda, a local function, an iterator or an async method
/// by the position of the method it is written in; it numbers a few other names in order of use
/// within a type or within the assembly; Burst numbers its wrappers across the assembly; and F#
/// names what it generates after the line of the source it stands on, so a line added above
/// renames it, and numbers those of one name across a file.
/// </summary>
/// <remarks>
/// Only these known counters are replaced. Every other part of a name stays, among them the
/// numbers that carry meaning, such as a generic arity, and the hash a static data field is
/// named by, and so does every string literal, matched whole before any counter. So an unknown
/// numbering scheme makes an unchanged method show as changed, never a change disappear. Each
/// counter is replaced by its order of first appearance in the text, per kind of counter. A bare
/// placeholder would merge two names that differ only in their number, such as two base-call
/// helpers one method uses.
/// </remarks>
public static class GeneratedNameNormalizer
{
    // A string literal of the disassembly, "...", with its escapes, matched whole and kept, so a
    // text in a string such as "a@1" is no counter. Then one alternative per counter, grouped by
    // the sequence the compiler draws it from:
    //   method:            <M>b__N_K lambda, <M>g__F|N_K local function, <M>d__N state machine,
    //                      <>c__DisplayClassN_K closure class, <>9__N_K cached lambda, <>c__N
    //                      lambda class of a generic method, <M>O__N_K method-group cache of a
    //                      generic method. A lambda or local function inside a closure class,
    //                      <M>b__K or <M>g__F|K, carries no method number.
    //   base:              <>n__N, which calls a base method from a lambda or state machine.
    //   cache:             <N>__M, a method-group cache field of the class <>O.
    //   anonymousType:     <>f__AnonymousTypeN, numbered per assembly.
    //   anonymousDelegate: <>f__AnonymousDelegateN, numbered per assembly.
    //   burst:             the eight hexadecimal digits before $BurstDirectCall or
    //                      $PostfixBurstDelegate, numbered per assembly.
    //   line:              F#'s line after the '@' of name@L, with the ordinal F# writes after it
    //                      as one counter, name@L-K: the class of a lambda, a closure, a sequence,
    //                      task or object expression, a lifted function or a module value's
    //                      field. F# writes the ordinal where the file has several classes of
    //                      one name and numbers them across the file, so a class of that name
    //                      added anywhere in the file, below as well, renumbers the others or
    //                      gives a lone one its -1. The name before the '@' ends in a letter, a
    //                      digit, an underscore or '$', in '|' for an active pattern, as
    //                      |Mapped|_|@12-1, or in a prime, as args'@12; F# writes one or more T
    //                      or D after some lines, as contains@459T and loop@523-4TT. Digits after
    //                      '@' that any other letter, a digit, an underscore, '@', '$' or '?'
    //                      follows are no line: C++/CLI's decorated names, as ?x@?1??main@@9@4HA,
    //                      write such digits. Over the names with '@' of 2,145 libraries counted
    //                      on 2026-11-28, the counter reads F#'s names alone, every ordinal with
    //                      its line.
    private static readonly Regex Counters = new(
        @"(?<literal>""(?:[^""\\\n]|\\.)*"")" +
        @"|(?<method>(?<=>b__)\d+(?=_\d)|(?<=>g__[^|'<>\s]*\|)\d+(?=_\d)|(?<=>d__)\d+" +
        @"|(?<=<>c__DisplayClass)\d+(?=_\d)|(?<=<>9__)\d+(?=_\d)|(?<=<>c__)\d+|(?<=>O__)\d+(?=_\d))" +
        @"|(?<base>(?<=<>n__)\d+)" +
        @"|(?<cache>(?<=<)\d+(?=>__))" +
        @"|(?<anonymousType>(?<=<>f__AnonymousType)\d+)" +
        @"|(?<anonymousDelegate>(?<=<>f__AnonymousDelegate)\d+)" +
        @"|(?<burst>(?<=_)[0-9A-F]{8}(?=\$(?:BurstDirectCall|PostfixBurstDelegate)))" +
        @"|(?<line>(?<=[\w$|']@)\d+(?:-\d+)?(?=[TD]*(?![\w@$?])))",
        RegexOptions.Compiled);

    private static readonly string[] Kinds = ["method", "base", "cache", "anonymousType", "anonymousDelegate", "burst", "line"];

    // A name of the disassembly in quotes that holds a line set aside and nothing a bare name
    // cannot hold, as 'tag@#1' made of 'tag@121-1', so the quotes go with the ordinal. A quote
    // escaped inside a name, as F# writes a prime, starts none, and string literals stay.
    // Library behavior, read in ICSharpCode.Decompiler 11.2.0.10050: the disassembler quotes a
    // name for the '-' of F#'s ordinal and writes it bare without one, tag@119. The case:
    // Compare_SetsAsideTheLinesInFSharpsNames_AndShowsAChangedLambdaUnderItsFunction in
    // FSharpCodeTests.
    private static readonly Regex QuotedLine = new(
        @"(?<literal>""(?:[^""\\\n]|\\.)*"")|(?<!\\)'(?<name>[\p{L}\p{Nd}_$@?`.]*@#\d+[\p{L}\p{Nd}_$@?`.]*)'",
        RegexOptions.Compiled);

    /// <summary>
    /// <paramref name="text"/> with each known counter replaced by <c>#</c> and its order of
    /// first appearance among the counters of its kind, starting at 1, and without the quotes
    /// around an F# name that only its ordinal needed.
    /// </summary>
    public static string Normalize(string text)
    {
        var numbers = new Dictionary<(string Kind, string Value), int>();
        var counts = new Dictionary<string, int>();
        var replaced = Counters.Replace(text, match =>
        {
            if (match.Groups["literal"].Success)
                return match.Value;
            var kind = Kinds.First(kind => match.Groups[kind].Success);
            if (!numbers.TryGetValue((kind, match.Value), out var number))
            {
                number = counts.GetValueOrDefault(kind) + 1;
                counts[kind] = number;
                numbers[(kind, match.Value)] = number;
            }
            return "#" + number;
        });
        return QuotedLine.Replace(replaced, match =>
            match.Groups["literal"].Success ? match.Value : match.Groups["name"].Value);
    }
}
