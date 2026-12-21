using System.ComponentModel;
using ICSharpCode.Decompiler.TypeSystem;
using ModelContextProtocol.Server;

namespace ILens.Tools;

[McpServerToolType]
public static class DigestTypesTool
{
    private static readonly Noun NameNoun = Noun.Regular("name");

    [McpServerTool(Name = "digest_types", ReadOnly = true),
     Description("A SHA-256 digest per type, for telling whether a type changed between two builds without " +
        "reading it. One line per type: its name and sha256: with 64 hexadecimal digits, or the reason a name finds " +
        "no type. Taken over what compare judges, so two builds give a type one digest exactly when compare reports " +
        "it unchanged, except where C++/CLI's anonymous namespaces get new codes. A nested type has its own digest. " +
        "The header names the digest's form; digests of different forms do not compare.")]
    public static string DigestTypes(
        AssemblyHostRegistry registry,
        [Description(ParameterDescriptions.Assembly)] string assembly,
        [Description("Fully qualified type names, e.g. 'System.IO.File'.")] string[] type_names)
    {
        if (type_names is not { Length: > 0 })
            throw new ArgumentException($"{nameof(type_names)} names no type.");

        using var lease = registry.GetOrLoad(assembly);
        var host = lease.Host;
        // A reference assembly's bodies are placeholders, so its digests would not change with its code.
        if (host.IsReferenceAssembly)
            throw AssemblyHost.ReferenceAssemblyError("there is no code to digest", AssemblyHost.AskForCodeElsewhere);

        var lines = new SortedSet<string>(StringComparer.Ordinal);
        var breaks = new SortedDictionary<string, bool>(StringComparer.Ordinal);
        foreach (var name in type_names)
        {
            ITypeDefinition type;
            // A name that finds no type is an answer for that name, not an error of the call: after
            // a new build some types are gone, and the client learns that the notes on them need a
            // check while the other names are still answered. The resolver's error is the reason.
            try
            {
                type = host.Resolver.ResolveType(name);
            }
            catch (ArgumentException missing)
            {
                lines.Add($"{name}: {missing.Message}");
                continue;
            }
            lines.Add($"{ReferenceFormatter.FormatTypeName(type)} {AssemblyComparer.Digest(host, type, breaks)}");
        }

        var answer = $"{NameNoun.Count(lines.Count)}, digest form {AssemblyComparer.DigestForm}:\n" + string.Join("\n", lines);
        var broken = BrokenBodies.Line(breaks.Keys.ToList(), breaks.Values.All(isMethod => isMethod), "Not read");
        return broken is null ? answer : answer + "\n" + broken;
    }
}
