using ICSharpCode.Decompiler.TypeSystem;

namespace ILens;

/// <summary>
/// The lines an answer ends with for the methods it names or shows calls to whose parameters are
/// passed by reference with a keyword ILens did not read (<see cref="ParameterPassing.KeywordIsUnknown"/>):
/// one line for the classes of each set of libraries that were not read, naming the classes those
/// methods are called on and why they were not read (<see cref="UnreadLibrary"/>), and one for
/// each class that was read and does not declare the method as called, as a library of another
/// version does. Two classes of one name from two libraries can each get a line, one not read and
/// one read without the method, and so can one class whose method its calls name through two such
/// libraries; the libraries a class was not read through share its one line.
/// </summary>
internal static class UnknownKeywords
{
    /// <summary>
    /// The lines for <paramref name="methods"/>, or null where none of them has a keyword that is
    /// unknown. <paramref name="what"/> writes what was not checked for the classes it is given,
    /// as their names joined; the reason follows it after a semicolon.
    /// </summary>
    public static string Lines(AssemblyHost host, IEnumerable<IMethod> methods, Func<string, string> what)
    {
        var classes = methods
            .Where(method => method.Parameters.Any(parameter => ParameterPassing.Of(parameter).KeywordIsUnknown))
            .SelectMany(method => ClassesOf(host, method))
            .OrderBy(found => found.Name, StringComparer.Ordinal)
            .ToList();
        if (classes.Count == 0)
            return null;

        var notRead = classes
            .Where(found => !found.Read)
            .GroupBy(found => found.Name)
            .Select(named => (Name: named.Key, Libraries: (IReadOnlyList<UnreadLibrary>)named
                .SelectMany(found => found.Libraries).Distinct().ToList()))
            .GroupBy(found => found.Libraries, SameLibraries)
            .Select(library => Line(library.Select(found => found.Name).ToList(),
                UnreadLibrary.Reason(library.Select(found => (found.Name, found.Libraries)))));
        var loaded = classes
            .Where(found => found.Read)
            .Select(found => found.Name)
            .Distinct()
            .Select(name => Line([name], $"{name} as loaded declares no such method"));
        return string.Join("\n", notRead.Concat(loaded));

        string Line(IReadOnlyList<string> on, string reason) =>
            $"Not checked: {what(string.Join(", ", on))}; {reason}";
    }

    /// <summary>
    /// The class of <paramref name="method"/>, a method whose keyword is unknown, as its lines in
    /// <see cref="Lines"/> name it, once for each reason: not read, with the libraries that
    /// explain why, and read without the method. The member reference rows the method was read
    /// from decide (<see cref="AssemblyHost.LibrariesOfCalls"/>): the type system resolves a class
    /// whose library it did not find in every loaded module, so the method can stand on a class
    /// of the same name from a library that was read, and a method read from rows of two
    /// libraries, one that holds the class and one that does not, gets both reasons. Without rows
    /// that name an assembly for the class, as for a call whose row names its class through no
    /// assembly, which no test writes, a class counts as read only where a library defines it,
    /// not where it is a stand-in the decompiler adds for a core type no library defines.
    /// </summary>
    /// <remarks>
    /// Library behavior, read in ICSharpCode.Decompiler 11.2.0.10050: TypeProvider.GetTypeFromReference
    /// takes a class whose library was not found from any loaded module that defines a class of its
    /// name; MetadataModule.CreateFakeMethod makes the method for a call its class does not declare
    /// without the token of the call's member reference; and the type system stands in for a core
    /// type no loaded file defines with a class whose module is no MetadataModule. The cases:
    /// Uses_GivesEachOfTwoClassesOfOneNameItsOwnReason and
    /// Uses_NamesTheLibraryNotFound_WhenAnotherLibraryHasAClassOfTheSameName in ByReferenceUseTests
    /// for the first two; for the stand-in, none: Uses_NamesTheLibraryNotFound_ForAClassTheDecompilerStandsIn
    /// meets one, but its call's row names a library, which decides first.
    /// </remarks>
    private static IEnumerable<(string Name, bool Read, IReadOnlyList<UnreadLibrary> Libraries)> ClassesOf(
        AssemblyHost host, IMethod method)
    {
        var type = (method.DeclaringType as ParameterizedType)?.GenericType ?? method.DeclaringType;
        var name = ReferenceFormatter.FormatTypeName(type);
        var fullName = ReferenceFormatter.FullTypeNameOf(type);
        if (fullName is { } named && host.LibrariesOfCalls(named, method) is { } calls)
        {
            if (calls.Unread.Count > 0)
                yield return (name, false, calls.Unread);
            if (calls.Found)
                yield return (name, true, []);
        }
        else if (type.GetDefinition() is { ParentModule: MetadataModule })
            yield return (name, true, []);
        else
            yield return (name, false, fullName is { } typeName ? host.UnreadLibrariesOf(typeName) : []);
    }

    /// <summary>Lists of libraries that name the same libraries in the same state.</summary>
    internal static readonly IEqualityComparer<IReadOnlyList<UnreadLibrary>> SameLibraries =
        EqualityComparer<IReadOnlyList<UnreadLibrary>>.Create(
            (left, right) => left.SequenceEqual(right),
            libraries => libraries.Aggregate(0, (hash, library) => HashCode.Combine(hash, library)));
}
