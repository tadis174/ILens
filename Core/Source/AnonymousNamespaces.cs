using System.Text.RegularExpressions;
using ICSharpCode.Decompiler.TypeSystem;

namespace ILens;

/// <summary>
/// The codes C++/CLI names its anonymous namespaces with, <c>?A0x</c> and eight hexadecimal
/// digits, paired between two builds of one library, so that the comparison sets them aside. A
/// function or variable of such a namespace is a member of the global type <c>&lt;Module&gt;</c>
/// whose name carries the code, as <c>?A0x132e1b53.SA_Maybe</c> or
/// <c>Microsoft.Internal.GDIExporter.?A0x1e2f089d.PixelEpsilon</c>, and the compiler gives the
/// namespace another code in another build, so that without the pairing every member of it reads
/// as removed and added, and every method that names one as changed.
/// </summary>
/// <remarks>
/// <para>
/// One library holds several such namespaces, each with its own code, and two of them can declare
/// members of one name, as a header declares them for each source file that includes it. So a
/// code is not set aside by a placeholder, which would pair the members of two namespaces, but
/// matched to a code of the other build by the members its namespace holds: a code both builds
/// name stays as it is; among the others, two whose namespaces hold the same members are paired
/// where no other code of either build holds those members; then two that share the most members,
/// where each is the other's best match and no other code shares as many. A code left unpaired
/// stays as it is, and its members read as removed or added.
/// </para>
/// <para>
/// A paired code is written as <c>?A0x#</c> and a number, the same in both builds, where the
/// comparison reads the two builds side by side: in the keys members are matched by, in the
/// declarations and the code it compares, and in the code a diff shows, as
/// <see cref="GeneratedNameNormalizer"/> writes the counters of generated names. A member's own
/// line keeps its build's code.
/// </para>
/// <para>
/// Measured on 2026-12-13 on the .NET desktop runtime's System.Printing.dll and
/// DirectWriteForwarder.dll, 8.0.26 against 10.0.15: the codes of those namespaces differ, and
/// System.Printing holds two namespaces under Microsoft.Internal.GDIExporter that both declare
/// PixelEpsilon and RasterizeBandPixelLimit. No type name in either library holds such a code, so
/// the codes are paired by the global type's members alone, and a type is matched by its name as
/// written. A type of such a namespace found in a library would falsify that: it would read as
/// removed and added. The cases: AnonymousNamespaceTests.
/// </para>
/// </remarks>
public sealed class AnonymousNamespaces
{
    private static readonly Regex Code = new(@"\?A0x[0-9a-fA-F]{8}", RegexOptions.Compiled);

    // A string literal, "...", with its escapes, matched whole and kept, as GeneratedNameNormalizer
    // keeps one, so that a code a string holds is no name; then a label Label wrote, then a code.
    private static readonly Regex CodeOutsideLiterals = new(
        @"(?<literal>""(?:[^""\\\n]|\\.)*"")|(?<label>\?A0x#\d+)|\?A0x[0-9a-fA-F]{8}", RegexOptions.Compiled);

    private const string Placeholder = "?A0x";

    /// <summary>The pairing of two builds with no such codes, which changes nothing.</summary>
    public static readonly AnonymousNamespaces None = new([]);

    private readonly Dictionary<string, string> _aToB;
    private readonly Dictionary<string, string> _bToA;
    private readonly Dictionary<string, string> _labelOfA;
    private readonly Dictionary<string, string> _labelOfB;
    private readonly Dictionary<string, (string A, string B)> _codesOfLabel;

    private AnonymousNamespaces(IReadOnlyList<(string A, string B)> pairs)
    {
        _aToB = pairs.ToDictionary(pair => pair.A, pair => pair.B, StringComparer.Ordinal);
        _bToA = pairs.ToDictionary(pair => pair.B, pair => pair.A, StringComparer.Ordinal);
        var labels = pairs.OrderBy(pair => pair.A, StringComparer.Ordinal)
            .Select((pair, index) => (pair, Label: $"{Placeholder}#{index + 1}")).ToList();
        _labelOfA = labels.ToDictionary(entry => entry.pair.A, entry => entry.Label, StringComparer.Ordinal);
        _labelOfB = labels.ToDictionary(entry => entry.pair.B, entry => entry.Label, StringComparer.Ordinal);
        _codesOfLabel = labels.ToDictionary(entry => entry.Label, entry => entry.pair, StringComparer.Ordinal);
    }

    /// <summary>
    /// The codes of the namespaces of the global types of <paramref name="a"/> and
    /// <paramref name="b"/> paired, each member read by <paramref name="key"/>, which names its
    /// kind, its name and its signature.
    /// </summary>
    public static AnonymousNamespaces Pair(ITypeDefinition a, ITypeDefinition b, Func<IMember, string> key)
    {
        var inA = MembersByCode(a, key);
        var inB = MembersByCode(b, key);
        var onlyA = inA.Keys.Where(code => !inB.ContainsKey(code)).Order(StringComparer.Ordinal).ToList();
        var onlyB = inB.Keys.Where(code => !inA.ContainsKey(code)).Order(StringComparer.Ordinal).ToList();
        if (onlyA.Count == 0 || onlyB.Count == 0)
            return None;

        var pairs = new List<(string A, string B)>();

        // Two codes whose namespaces hold the same members, where no other code holds them.
        var setsA = onlyA.GroupBy(code => Signature(inA[code])).Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single(), StringComparer.Ordinal);
        foreach (var group in onlyB.GroupBy(code => Signature(inB[code])).Where(group => group.Count() == 1))
        {
            if (setsA.TryGetValue(group.Key, out var codeA))
                pairs.Add((codeA, group.Single()));
        }

        // Then two that share the most members, each the other's one best match, until none is left.
        var leftA = onlyA.Where(code => !pairs.Any(pair => pair.A == code)).ToList();
        var leftB = onlyB.Where(code => !pairs.Any(pair => pair.B == code)).ToList();
        for (var paired = true; paired && leftA.Count > 0 && leftB.Count > 0;)
        {
            paired = false;
            foreach (var codeA in leftA.ToList())
            {
                if (BestMatch(inA[codeA], leftB, inB) is not { } codeB
                    || BestMatch(inB[codeB], leftA, inA) != codeA)
                    continue;
                pairs.Add((codeA, codeB));
                leftA.Remove(codeA);
                leftB.Remove(codeB);
                paired = true;
            }
        }
        return pairs.Count == 0 ? None : new AnonymousNamespaces(pairs);
    }

    /// <summary>
    /// <paramref name="text"/>, read in build A or, with <paramref name="inB"/>, in build B, with
    /// each paired code written as its pair's <c>?A0x#</c> and number, outside string literals.
    /// </summary>
    public string Label(string text, bool inB)
    {
        var labels = inB ? _labelOfB : _labelOfA;
        return labels.Count == 0 || text is null
            ? text
            : CodeOutsideLiterals.Replace(text, match => match.Groups["literal"].Success || match.Groups["label"].Success
                ? match.Value
                : labels.GetValueOrDefault(match.Value, match.Value));
    }

    /// <summary>
    /// <paramref name="name"/>, a member's name as a caller wrote it with either build's code, or
    /// with the label a diff writes for a paired code, as build A or, with <paramref name="inB"/>,
    /// build B names that member.
    /// </summary>
    public string NameIn(string name, bool inB)
    {
        var other = inB ? _aToB : _bToA;
        return other.Count == 0 || name is null
            ? name
            : CodeOutsideLiterals.Replace(name, match =>
                match.Groups["label"].Success && _codesOfLabel.TryGetValue(match.Value, out var codes) ? (inB ? codes.B : codes.A)
                : match.Groups["label"].Success || match.Groups["literal"].Success ? match.Value
                : other.GetValueOrDefault(match.Value, match.Value));
    }

    /// <summary>
    /// For each code the names of <paramref name="type"/>'s members carry, the keys of the members
    /// whose names carry it, each with every code written as the bare placeholder.
    /// </summary>
    private static Dictionary<string, HashSet<string>> MembersByCode(ITypeDefinition type, Func<IMember, string> key)
    {
        var byCode = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        if (type is null)
            return byCode;
        var members = type.DeclaredMethods().Cast<IMember>()
            .Concat(type.Fields).Concat(type.Properties).Concat(type.Events);
        foreach (var member in members)
        {
            var codes = Code.Matches(member.Name);
            if (codes.Count == 0)
                continue;
            var bare = Code.Replace(key(member), Placeholder);
            foreach (var code in codes.Select(match => match.Value).Distinct())
            {
                if (!byCode.TryGetValue(code, out var keys))
                    byCode[code] = keys = new HashSet<string>(StringComparer.Ordinal);
                keys.Add(bare);
            }
        }
        return byCode;
    }

    private static string Signature(HashSet<string> keys) => string.Join("\n", keys.Order(StringComparer.Ordinal));

    /// <summary>
    /// The code among <paramref name="candidates"/> whose members share the most with
    /// <paramref name="keys"/>, or null where none shares any or two share the most.
    /// </summary>
    private static string BestMatch(HashSet<string> keys, IReadOnlyList<string> candidates,
        Dictionary<string, HashSet<string>> members)
    {
        var ranked = candidates.Select(code => (Code: code, Shared: members[code].Count(keys.Contains)))
            .Where(entry => entry.Shared > 0)
            .OrderByDescending(entry => entry.Shared)
            .Take(2)
            .ToList();
        return ranked.Count == 0 || (ranked.Count == 2 && ranked[0].Shared == ranked[1].Shared) ? null : ranked[0].Code;
    }
}
