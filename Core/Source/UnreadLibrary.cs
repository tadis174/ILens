using System.Reflection.Metadata;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.Decompiler.TypeSystem;

namespace ILens;

/// <summary>
/// What the reference search made of the library a class comes from, for a class ILens did not
/// read: the library was not loaded, the library was never searched for, the file found under
/// its name holds another assembly, or the library was loaded and does not hold the class. An
/// answer that leaves something out for want of the class says which, since each calls for
/// something else: a folder to add, nothing a folder can change, a file that is not what its
/// name says, or another build of the library.
/// </summary>
/// <remarks>
/// <para>
/// A reference finds its library as ILSpy's type system finds it, among the loaded modules by
/// the assembly name inside the file. The reference search finds a file by the file's name, so
/// a file named for the library that holds another assembly is loaded and is not that library.
/// </para>
/// <para>
/// A library that forwards the class is followed to the library it forwards to, as the type
/// system follows it, so the answer names the library the class is missing in and not one that
/// only passes the name on.
/// </para>
/// <para>
/// The search is asked for the libraries the inspected assembly references and for those a
/// loaded library forwards a type to, and not for what the other libraries reference. So the
/// base class of another library's class can come from a library that was never searched for,
/// and is not read although the file may lie in an allowed root.
/// </para>
/// <para>
/// Library behavior, read in ICSharpCode.Decompiler 11.3.0.10298:
/// <c>TypeProvider.GetTypeFromReference</c> looks for the class in the library the reference
/// resolves to, and in every loaded module where it resolves to none;
/// <c>DefaultAssemblyReference.Resolve</c>, <c>MetadataModule.GetTypeDefinition</c> and
/// <c>MetadataModule.ResolveForwardedType</c> find a library and follow a forward as described;
/// <c>DecompilerTypeSystem.InitializeCoreAsync</c> searches for the libraries described, and for
/// an assembly built for .NET, .NET Core or .NET Standard also for
/// <see cref="AlwaysSearchedForNet"/>. The cases: UnreadLibraryTests, which pin the answers and
/// not the rules behind them; for the two libraries always searched for, none, since every .NET
/// runtime holds both.
/// </para>
/// </remarks>
/// <param name="Name">The library, as the reference to it names it.</param>
/// <param name="Version">The version that reference asks for.</param>
/// <param name="File">The file loaded for the library, or null when none was.</param>
/// <param name="FoundVersion">The version of the assembly in that file, when it is the library.</param>
/// <param name="Holds">The assembly that file holds, when it is another one.</param>
/// <param name="Searched">Whether the reference search was asked for the library.</param>
public sealed record UnreadLibrary(
    string Name, Version Version, string File, Version FoundVersion, string Holds, bool Searched = true)
{
    // A chain of forwards in valid metadata is one or two steps long; the bound ends a cycle.
    private const int MaxForwards = 8;

    /// <summary>
    /// The libraries the decompiler searches for whether or not an assembly built for .NET, .NET
    /// Core or .NET Standard references them.
    /// </summary>
    private static readonly string[] AlwaysSearchedForNet =
        ["System.Runtime.InteropServices", "System.Runtime.CompilerServices.Unsafe"];

    /// <summary>
    /// What stands for the library of a class of the assembly itself whose base types cannot be
    /// decoded (<see cref="TypeWalker.UndecodableBase"/>): no library is missing, and
    /// <see cref="Reason"/> says that the class's base types cannot be decoded.
    /// </summary>
    public static readonly UnreadLibrary Undecodable = new(null, null, null, null, null);

    /// <summary>The library as an answer names it, <c>Name, Version=…</c>.</summary>
    public string Reference => SymbolResolver.FormatAssembly(Name, Version);

    /// <summary>
    /// The libraries the reference rows of <paramref name="referencing"/> name for
    /// <paramref name="type"/>, a class that was not read, and the library its exported-type row
    /// forwards the class to, each as <paramref name="loaded"/> holds it: one unless the rows
    /// disagree, none when no row names an assembly. A library the class is found through is
    /// left out, since it is not why the class was not read: an assembly with other libraries
    /// merged into it can name one class through two libraries, and only one of them fails.
    /// </summary>
    /// <param name="loaded">
    /// The type system that holds what the reference search found, the decompiler's.
    /// </param>
    public static IReadOnlyList<UnreadLibrary> Of(ICompilation loaded, MetadataFile referencing, FullTypeName type)
    {
        var assemblies = SymbolResolver.AssembliesReferencedFor(referencing.Metadata, type).ToList();
        // A class the assembly forwards and names nowhere else has no reference row; the forward
        // is the assembly's own record of where the class went.
        if (ForwardOf(referencing, type) is { } forward && !assemblies.Contains(forward))
            assemblies.Add(forward);
        return assemblies
            .Select(assembly => Follow(loaded, assembly.Name, assembly.Version, type))
            .OfType<UnreadLibrary>()
            .Distinct()
            .ToList();
    }

    /// <summary>
    /// The libraries <paramref name="rows"/>, member reference rows of
    /// <paramref name="referencing"/> a method was read from (<see cref="CallRows"/>), name for
    /// <paramref name="type"/>, each as <paramref name="loaded"/> holds it, apart: those the type
    /// system does not find the class through, and whether it finds it through any. Null where no
    /// row names an assembly for the class. A method the type system put on a class of the same
    /// name from another library, because the library its call names was not found, gets that
    /// library here.
    /// </summary>
    public static (IReadOnlyList<UnreadLibrary> Unread, bool Found)? OfCalls(ICompilation loaded,
        MetadataFile referencing, FullTypeName type, IEnumerable<MemberReferenceHandle> rows)
    {
        var followed = rows
            .Select(row => SymbolResolver.AssemblyReferencedBy(referencing.Metadata, row, type))
            .OfType<(string Name, Version Version)>()
            .Distinct()
            .Select(assembly => Follow(loaded, assembly.Name, assembly.Version, type))
            .ToList();
        return followed.Count == 0
            ? null
            : (followed.OfType<UnreadLibrary>().Distinct().ToList(), followed.Any(library => library is null));
    }

    /// <summary>
    /// Why the classes of <paramref name="unread"/> were not read, as an answer says it after
    /// what it left out for want of them. Each class comes with the libraries its references
    /// name; a class without any is one no reference row attributes to an assembly, and one with
    /// <see cref="Undecodable"/> is a class of the assembly whose base types cannot be decoded.
    /// </summary>
    public static string Reason(IEnumerable<(string Type, IReadOnlyList<UnreadLibrary> Libraries)> unread)
    {
        var all = unread.DistinctBy(unreadClass => unreadClass.Type).ToList();
        var undecodable = all.Where(unreadClass => unreadClass.Libraries.Contains(Undecodable))
            .Select(unreadClass => unreadClass.Type).Order(StringComparer.Ordinal).ToList();
        var classes = all.Where(unreadClass => !unreadClass.Libraries.Contains(Undecodable)).ToList();
        var clauses = new List<string>();
        if (undecodable.Count > 0)
            clauses.Add($"the base types of {string.Join(" and ", undecodable)} cannot be decoded");

        // The libraries that were not loaded share one sentence: those the references to one
        // class disagree on are joined by "or", those of several classes by "and".
        var notLoaded = new List<string>();
        foreach (var (_, libraries) in classes)
        {
            var named = string.Join(" or ",
                libraries.Where(library => library is { File: null, Searched: true }).Select(library => library.Reference));
            if (named.Length > 0 && !notLoaded.Contains(named))
                notLoaded.Add(named);
        }
        var unattributed = classes.Count(unreadClass => unreadClass.Libraries.Count == 0);
        if (unattributed > 0)
            notLoaded.Add($"the assembly that defines {(unattributed == 1 ? "it" : "them")}");
        if (notLoaded.Count > 0)
            clauses.Add("ILens could not load " + string.Join(" and ", notLoaded));

        var notSearched = classes.SelectMany(unreadClass => unreadClass.Libraries)
            .Where(library => !library.Searched)
            .Select(library => library.Reference)
            .Distinct()
            .ToList();
        if (notSearched.Count > 0)
            clauses.Add($"ILens reads only the libraries this assembly references, not {string.Join(" or ", notSearched)}");

        var found = classes.SelectMany(unreadClass => unreadClass.Libraries
            .Where(library => library.File is not null)
            .Select(library => (Library: library, unreadClass.Type)));
        foreach (var types in found.GroupBy(pair => pair.Library, pair => pair.Type))
        {
            var library = types.Key;
            clauses.Add(library.Holds is { } other
                ? $"ILens could not load {library.Reference}: the file found, {library.File}, holds the assembly {other}"
                : $"{library.Name} as loaded from {library.File}" +
                    (library.FoundVersion is null ? "" : $", Version={library.FoundVersion},") +
                    $" does not hold {string.Join(" or ", types)}" +
                    (library.FoundVersion is null || library.FoundVersion.Equals(library.Version)
                        ? ""
                        : $"; referenced is Version={library.Version}"));
        }
        return string.Join("; ", clauses);
    }

    /// <summary>
    /// The library named <paramref name="name"/> as <paramref name="loaded"/> holds it, or the
    /// library at the end of the forwards when it forwards <paramref name="type"/>. Null when
    /// the type system finds <paramref name="type"/> through that library.
    /// </summary>
    private static UnreadLibrary Follow(ICompilation loaded, string name, Version version, FullTypeName type)
    {
        var modules = loaded.Modules.OfType<MetadataModule>().ToList();
        if (Named(name)?.GetTypeDefinition(type) is not null)
            return null;

        for (var step = 0; ; step++)
        {
            var library = Named(name);
            if (library is null)
            {
                var namedLikeIt = modules.FirstOrDefault(module =>
                    Is(Path.GetFileNameWithoutExtension(module.MetadataFile.FileName), name));
                return new(name, version, namedLikeIt?.MetadataFile.FileName, null, namedLikeIt?.AssemblyName,
                    Searched: namedLikeIt is not null || WasSearchedFor(loaded, name));
            }

            if (step == MaxForwards || ForwardOf(library.MetadataFile, type) is not { } target)
            {
                var metadata = library.MetadataFile.Metadata;
                return new(name, version, library.MetadataFile.FileName,
                    metadata.IsAssembly ? metadata.GetAssemblyDefinition().Version : null, null);
            }
            (name, version) = target;
        }

        MetadataModule Named(string assembly) => modules.FirstOrDefault(module => Is(module.AssemblyName, assembly));
        static bool Is(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Whether the reference search was asked for the library named <paramref name="name"/>: the
    /// inspected assembly, <paramref name="loaded"/>'s main module, references it, a loaded module
    /// forwards a type to it, or it is one of <see cref="AlwaysSearchedForNet"/>.
    /// </summary>
    private static bool WasSearchedFor(ICompilation loaded, string name)
    {
        if (AlwaysSearchedForNet.Contains(name, StringComparer.OrdinalIgnoreCase)
            && loaded.MainModule.MetadataFile.DetectTargetFrameworkId() is { } target
            && (target.StartsWith(".NETCoreApp", StringComparison.OrdinalIgnoreCase)
                || target.StartsWith(".NETStandard", StringComparison.OrdinalIgnoreCase)))
            return true;

        return loaded.Modules.OfType<MetadataModule>().Any(module =>
        {
            var metadata = module.MetadataFile.Metadata;
            var references = module == loaded.MainModule
                ? metadata.AssemblyReferences
                : metadata.ExportedTypes
                    .Select(type => metadata.GetExportedType(type).Implementation)
                    .Where(implementation => implementation.Kind == HandleKind.AssemblyReference)
                    .Select(implementation => (AssemblyReferenceHandle)implementation)
                    .Distinct();
            return references.Any(reference => string.Equals(
                metadata.GetString(metadata.GetAssemblyReference(reference).Name), name, StringComparison.OrdinalIgnoreCase));
        });
    }

    /// <summary>
    /// The library that <paramref name="library"/> forwards <paramref name="type"/> to, or null
    /// when it forwards it nowhere. Asked for the outermost type, as the type system asks.
    /// </summary>
    private static (string Name, Version Version)? ForwardOf(MetadataFile library, FullTypeName type)
    {
        var metadata = library.Metadata;
        try
        {
            EntityHandle implementation = library.GetTypeForwarder(new FullTypeName(type.TopLevelTypeName));
            for (var depth = 0; depth <= MaxForwards && implementation.Kind == HandleKind.ExportedType && !implementation.IsNil; depth++)
                implementation = metadata.GetExportedType((ExportedTypeHandle)implementation).Implementation;
            return SymbolResolver.AssemblyOf(metadata, implementation);
        }
        catch (BadImageFormatException)
        {
            return null;
        }
    }
}
