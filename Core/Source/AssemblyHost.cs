using System;
using System.IO;
using System.Reflection.Metadata;
using System.Text;
using System.Threading;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.CSharp.OutputVisitor;
using ICSharpCode.Decompiler.CSharp.Syntax;
using ICSharpCode.Decompiler.CSharp.Transforms;
using ICSharpCode.Decompiler.Disassembler;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.Decompiler.TypeSystem;
using ICSharpCode.Decompiler.TypeSystem.Implementation;
using ICSharpCode.ILSpyX;
using ICSharpCode.ILSpyX.Analyzers;

namespace ILens;

/// <summary>
/// Loads a .NET assembly and provides decompilation and analysis infrastructure.
/// One per loaded assembly; cached by <see cref="AssemblyHostRegistry"/>.
/// </summary>
public sealed class AssemblyHost : IDisposable
{
    private readonly object _decompilerLock = new();
    private readonly DecompilerSettings _settings = CreateSettings();
    private readonly CSharpDecompiler _decompiler;
    private CSharpDecompiler _positionalDecompiler;  // created on first use; guarded by _decompilerLock
    private CSharpDecompiler _fieldDecompiler;  // created on first use; guarded by _decompilerLock
    private readonly Lazy<DecompilerTypeSystem> _spanTypeSystem;  // FitsExtension's; built on first use
    private readonly KeepOneField _keepOneField = new();  // _fieldDecompiler's pruning step
    private readonly AssemblyList _assemblyList;
    private readonly LoadedAssembly _loadedAssembly;
    private readonly PEFile _peFile;
    // Why ILSpyX's analyzers are not run on the assembly, or null where they are; see RunAnalyzer.
    private readonly string _analyzersRefused;
    private readonly ReferenceResolver _references;
    private bool _disposed;  // guarded by _decompilerLock

    // What MethodUnit and MethodParts learn about a method or type, kept because every method
    // body names the same few thousand ones again; guarded by _decompilerLock.
    private readonly Dictionary<MethodDefinitionHandle, bool> _joinsUnit = new();
    private readonly Dictionary<MethodDefinitionHandle, bool> _localFunctions = new();
    private readonly Dictionary<MethodDefinitionHandle, bool> _generatedMethods = new();
    private readonly Dictionary<TypeDefinitionHandle, bool> _stateMachineClasses = new();
    private readonly Dictionary<TypeDefinitionHandle, ITypeDefinition> _classOwners = new();
    private readonly Dictionary<MemberReferenceHandle, MethodDefinitionHandle> _referencedMethods = new();
    private readonly Dictionary<TypeSpecificationHandle, TypeDefinitionHandle> _instantiatedTypes = new();

    // The methods that only pass a call on, with the code that calls each (see Proxies); read at
    // the first question that needs them; guarded by _decompilerLock.
    private Dictionary<MethodDefinitionHandle, Proxy> _proxies;

    // The method whose code creates each class F# generates or calls each function it lifted
    // out of another (see FSharpOrigins); read at the first question that needs them; guarded
    // by _decompilerLock.
    private Dictionary<EntityHandle, MethodDefinitionHandle> _fsharpOrigins;

    // The methods whose code breaks off inside an instruction (see BodiesBreakingOff); read at
    // the first answer that needs them; guarded by _decompilerLock.
    private IReadOnlySet<MethodDefinitionHandle> _bodiesBreakingOff;

    // The methods whose code or signature names an array of a rank the runtime refuses (see
    // NotCheckedRefusedRanks); read at the first answer that needs them; guarded by
    // _decompilerLock.
    private IReadOnlySet<MethodDefinitionHandle> _refusedRanks;

    // The member reference rows the scans read each method from whose keyword is unknown (see
    // LibrariesOfCalls); thread-safe on its own.
    private readonly CallRows _calls = new();

    /// <summary>
    /// Type system from the LoadedAssembly — symbols from this are compatible
    /// with the ILSpyX analyzer infrastructure.
    /// </summary>
    public ICompilation TypeSystem { get; }

    public string AssemblyPath { get; }

    /// <summary>
    /// The length and write time the assembly's file had before the host read it. A file that
    /// changes while the host reads it therefore shows another stamp at the next call, which
    /// gets a new host (<see cref="AssemblyHostRegistry"/>).
    /// </summary>
    public FileStamp FileStamp { get; }

    /// <summary>
    /// The libraries the host read as the assembly's references from under an allowed root, each
    /// with the stamp its file had before the host read it. A build can replace such a library
    /// while the host lives, so a library that changed gets the assembly a new host as its own
    /// file does (<see cref="AssemblyHostRegistry"/>).
    /// </summary>
    public ReferenceStamps ReferenceStamps { get; }

    /// <summary>
    /// Whether the assembly is a reference assembly: its row carries
    /// <c>System.Runtime.CompilerServices.ReferenceAssemblyAttribute</c>, which says that it holds
    /// a library's declarations without their code. Its methods have no body, an empty one or one
    /// that throws null, by the tool that wrote it, so no body of it says what the library does.
    /// The mark is read as ILSpy's <c>IsReferenceAssembly</c> reads it, but the file's path is not
    /// read, which that method also takes for one: under <c>Microsoft.NET\Framework</c> or
    /// <c>dotnet\shared</c> lie the libraries the runtime runs.
    /// </summary>
    public bool IsReferenceAssembly { get; }

    /// <summary>The error for a file ILens cannot read as a .NET assembly, with the reason.</summary>
    private ArgumentException NotAnAssembly(string reason) => new($"{AssemblyPath} is not a .NET assembly: {reason}.");

    /// <summary>
    /// Whether the file begins with two zero bytes, as no Windows library, program or object file
    /// does: the reader of PE files reads a file that does not begin with 'MZ' as an object file,
    /// whose first two bytes name its machine, and takes zero bytes there for an object file of no
    /// machine.
    /// </summary>
    private static bool BeginsWithNoMachine(string path)
    {
        Span<byte> head = stackalloc byte[2];
        try
        {
            using var file = File.OpenRead(path);
            return file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) == head.Length
                && head[0] == 0 && head[1] == 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Whether the file begins as a native library or program of Linux or macOS does, which the
    /// reader of PE files only calls a format it does not read: ELF, a Mach-O file of either byte
    /// order and word size, or a universal Mach-O file, with 32 or 64 bit offsets. A Java class file
    /// begins as a universal file with 32 bit offsets does, followed by its version, 45 or more, where
    /// a universal file counts its architectures,
    /// a handful; a count above 30 is taken for a class file.
    /// </summary>
    private static bool IsUnixNativeLibrary(string path)
    {
        Span<byte> head = stackalloc byte[8];
        try
        {
            using var file = File.OpenRead(path);
            if (file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) < head.Length)
                return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        uint magic = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(head);
        return magic switch
        {
            0x7F454C46 => true,                                     // ELF
            0xFEEDFACE or 0xFEEDFACF or 0xCEFAEDFE or 0xCFFAEDFE => true,  // Mach-O
            0xCAFEBABE or 0xCAFEBABF => System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(head[4..]) is > 0 and <= 30,
            _ => false,
        };
    }

    /// <summary>
    /// Symbol resolver bound to this host's type system. Lazily constructed on
    /// first access. A race between concurrent readers costs at most a second
    /// resolver, which builds its own tables when asked.
    /// </summary>
    public SymbolResolver Resolver => _resolver ??=
        new SymbolResolver(TypeSystem, ReadExternalBases, FindExternalType, UnreadLibrariesOf, ReferencedMembersOf, FitsExtension,
            () => _decompiler.TypeSystem, NotFoundLeftOut);
    private SymbolResolver _resolver;

    /// <summary>
    /// Read the assembly at <paramref name="assemblyPath"/>, whose file had
    /// <paramref name="fileStamp"/> before, and its references, those under an allowed root through
    /// <paramref name="images"/>. <paramref name="gone"/> names the libraries that a host this one
    /// replaces had read and whose files were gone when it was replaced: where this host finds one
    /// no more, it looks for it again at each call, since a build may be writing it anew.
    /// </summary>
    public AssemblyHost(string assemblyPath, PathGuard guard, FileStamp fileStamp, ReferenceImages images,
        IReadOnlyList<string> gone)
    {
        AssemblyPath = Path.GetFullPath(assemblyPath);
        FileStamp = fileStamp;
        if (!File.Exists(AssemblyPath))
            throw new FileNotFoundException($"Assembly not found: {AssemblyPath}.");

        // Set up ILSpyX's AssemblyList and LoadedAssembly
        var settingsProvider = new StubSettingsProvider();
        var manager = new AssemblyListManager(settingsProvider);
        _assemblyList = manager.LoadList("explorer");
        _loadedAssembly = _assemblyList.OpenAssembly(AssemblyPath);

        // Wait for the assembly to load and get its type system
        // (LoadedAssembly loads asynchronously). A file that is no .NET assembly gets a sentence
        // saying so rather than the exception of the library that reads it.
        // Library behavior, read in ICSharpCode.Decompiler 11.3.0.10298: SingleFileBundle finds a
        // single-file bundle by its signature, and PEFile throws MetadataFileNotSupportedException
        // for a PE or object file without .NET metadata, a file of 64 zero bytes included.
        // Library behavior, read in ICSharpCode.ILSpyX 11.3.0.10298: the load task throws
        // MetadataFileNotSupportedException for a PE file without .NET metadata, and reads a file no
        // loader takes, one that does not begin with 'MZ' included, as such a PE file; it throws
        // BadImageFormatException for a format it does not read, loads a single-file bundle or a ZIP
        // archive as a package without a metadata file, and a portable program database as a
        // metadata-only file, for which GetTypeSystemOrNull returns null. The cases:
        // AFileThatIsNoAssembly_GetsASentenceSayingSo, AFileThatHoldsNoAssemblyOfItsOwn_GetsASentenceSayingWhatItIs
        // and ANativeLibrary_GetsASentenceSayingItIsNoAssembly in ObjectMemberTests.
        ICSharpCode.ILSpyX.FileLoaders.LoadResult loaded;
        try
        {
            loaded = _loadedAssembly.GetLoadResultAsync().GetAwaiter().GetResult();
        }
        catch (MetadataFileNotSupportedException)
        {
            throw BeginsWithNoMachine(AssemblyPath)
                ? new ArgumentException($"{AssemblyPath} is not a .NET assembly ILens can read: Unknown file format.")
                : NotAnAssembly("it holds no .NET metadata, as a native library does");
        }
        catch (BadImageFormatException e)
        {
            throw IsUnixNativeLibrary(AssemblyPath)
                ? NotAnAssembly("it holds no .NET metadata, as a native library does")
                : new ArgumentException($"{AssemblyPath} is not a .NET assembly ILens can read: {e.Message}");
        }
        if (loaded.Package is { } package)
            throw NotAnAssembly(package.Kind == LoadedPackage.PackageKind.Bundle
                ? "it is a single-file application, which bundles its assemblies into the program file; inspect them where it was built, or extract them first"
                : "it is a ZIP archive, such as a NuGet package; unpack it and inspect the assemblies it holds");
        TypeSystem = _loadedAssembly.GetTypeSystemOrNull()
            ?? throw (_loadedAssembly.GetMetadataFileOrNull() is { IsMetadataOnly: true }
                ? NotAnAssembly("it holds metadata alone, as a program database does")
                : new InvalidOperationException($"Failed to load type system from {AssemblyPath}."));

        // _peFile is the assembly as ILSpyX loaded it, whose metadata and method bodies the
        // scanners read directly and over which the decompiler is built below, a Windows Runtime
        // file excepted.
        _peFile = _loadedAssembly.GetMetadataFileOrNull() as PEFile
            ?? throw new InvalidOperationException(
                $"Failed to load PE file from {AssemblyPath}.");
        IsReferenceAssembly = CarriesAssemblyAttribute(_peFile.Metadata, "System.Runtime.CompilerServices.ReferenceAssemblyAttribute");
        // The resolver looks for a reference by its file name next to the module that references
        // it, then in the assembly's own directory and at the top of each allow-root in the order
        // given. For a .NET Core or .NET Standard target it looks after them in the package folders
        // of the dependency manifest beside the assembly and in the installed shared runtime; for
        // every target it ends among the installed .NET Framework libraries and in the Global
        // Assembly Cache, and a Windows Runtime reference it looks for among the Windows metadata
        // files alone. A mod's game and engine assemblies often sit in an allow-root of their own,
        // and without them the decompiled code has gaps and numbers where enum names belong. The
        // search does not descend into a root: a tree holding several builds of one assembly, such
        // as a game's older versions, would leave the choice to the order of the walk. An allow-root
        // comes before the installed runtime, so for a .NET Core target a file of the runtime's that
        // it finds in an old framework's folder, such as a Unity game's, or of a version older than
        // the reference asks for, is taken from the installed runtime instead (InstalledFramework).
        // For an assembly built for the .NET Framework, or for no target the search knows, that
        // names no .NET core library, the search ends in a .NET runtime's folder, whose files are
        // .NET's, not the .NET Framework's, so a file found only there is refused (NetRuntimeFolders).
        // The resolver is given no file name of the assembly: with one, it would read the manifest
        // itself and look at every folder it names, wherever it lies. DependencyManifest reads it
        // instead and keeps the folders under a NuGet package root, and the assembly's own
        // directory is added first, where the resolver would add it.
        var targetFramework = _peFile.DetectTargetFrameworkId();
        var referenceSearch = new UniversalAssemblyResolver(
            mainAssemblyFileName: null,
            throwOnError: false,
            targetFramework);
        referenceSearch.AddSearchDirectory(Path.GetDirectoryName(AssemblyPath));
        foreach (var root in guard.AllowedRoots)
            referenceSearch.AddSearchDirectory(root);
        var manifest = DependencyManifest.Beside(AssemblyPath, targetFramework);
        foreach (var folder in manifest.PackageFolders)
            referenceSearch.AddSearchDirectory(folder);
        _analyzersRefused = NamedByNoFileName(_peFile.Metadata) is { } named
            ? $"it names {named}, which is not a file name"
            : manifest.LeadsOut;
        var installedFramework = InstalledFramework.For(targetFramework, _peFile.Metadata);
        var netRuntimes = NetRuntimeFolders.For(targetFramework, _peFile.Metadata,
            [Path.GetDirectoryName(AssemblyPath), .. guard.AllowedRoots]);
        _references = new ReferenceResolver(referenceSearch, guard, installedFramework, netRuntimes, images);

        // A host that fails to be built is never closed, so the libraries it holds are let go here.
        try
        {
            // Built over the file the host has read, so that the file is read once and the type
            // system and the decompiler hold the same build. A Windows Runtime file is read again
            // with the projections the decompiler writes it with, which ILSpyX's list does not
            // apply, so that ILens's own type system keeps the file's raw types.
            // Library behavior, read in ICSharpCode.ILSpyX 11.3.0.10298 and ICSharpCode.Decompiler
            // 11.3.0.10298: AssemblyListManager's ApplyWinRTProjections is false unless set, while
            // CSharpDecompiler's constructor from a path projects as ApplyWindowsRuntimeProjections
            // says, true by default; built over the list's file, decompile of a type of
            // Windows.Storage.winmd wrote the raw Windows Runtime interfaces in place of
            // IReadOnlyList<T>. A reader made without projections reports every file's
            // MetadataKind as Ecma335, so the file is told by its metadata version text, which
            // names WindowsRuntime, as System.Reflection.Metadata tells it with projections.
            _decompiler = DecompilerSteps.AddTo(
                _peFile.Metadata.MetadataVersion.Contains("WindowsRuntime", StringComparison.Ordinal)
                    ? new CSharpDecompiler(AssemblyPath, _references, _settings)
                    : new CSharpDecompiler(_peFile, _references, _settings));
        }
        catch
        {
            _references.Dispose();
            throw;
        }
        ReferenceStamps = _references.Stamps(gone);
        _spanTypeSystem = new(BuildSpanTypeSystem);

        // A constant or a default of this assembly that is a value of an enum another assembly
        // defines is written by the enum's member, read where the decompiler reads that assembly.
        ConstantFormatter.ReadEnumsThrough(TypeSystem.MainModule, name => FindExternalType([name]));

        // Whether a member of this assembly without the new-slot flag overrides, where the F#
        // compiler wrote the assembly, is read where the decompiler reads the base classes other
        // assemblies define.
        Overriding.ReadBasesThrough(TypeSystem.MainModule,
            member => (IMember)_decompiler.TypeSystem.MainModule.ResolveEntity(member.MetadataToken));
    }

    /// <summary>
    /// The first reference or module file the assembly names by anything
    /// <see cref="PathGuard.AdmitsReferenceName"/> does not admit, as an answer names it, such as
    /// <c>a reference ..\Lib</c>, or null: the names a type system built over the assembly looks
    /// up, as ILSpyX's analyzers build one (<see cref="RunAnalyzer"/>). Every file row counts, also
    /// one a type system does not look up, since a file row's name must be a plain file name.
    /// </summary>
    private static string NamedByNoFileName(MetadataReader metadata)
    {
        foreach (var handle in metadata.AssemblyReferences)
            if (metadata.GetString(metadata.GetAssemblyReference(handle).Name) is var reference
                && !PathGuard.AdmitsReferenceName(reference))
                return $"a reference {reference}";
        foreach (var handle in metadata.AssemblyFiles)
            if (metadata.GetString(metadata.GetAssemblyFile(handle).Name) is var module
                && !PathGuard.AdmitsReferenceName(module))
                return $"a module file {module}";
        return null;
    }

    /// <summary>
    /// Whether the assembly row carries the attribute of the reflection name
    /// <paramref name="attribute"/>, such as ReferenceAssemblyAttribute (<see cref="IsReferenceAssembly"/>).
    /// ILSpy's DetectTargetFrameworkId, which the constructor runs, reads the same rows and passes
    /// over one it cannot read, so a malformed attribute row does not end the load here either.
    /// </summary>
    internal static bool CarriesAssemblyAttribute(MetadataReader metadata, string attribute)
    {
        if (!metadata.IsAssembly)
            return false;
        foreach (var handle in metadata.GetAssemblyDefinition().GetCustomAttributes())
        {
            try
            {
                if (metadata.GetCustomAttribute(handle).GetAttributeType(metadata).GetFullTypeName(metadata).ReflectionName
                    == attribute)
                    return true;
            }
            catch (BadImageFormatException)
            {
            }
        }
        return false;
    }

    /// <summary>
    /// The error for a question that reads code, asked of a reference assembly
    /// (<see cref="IsReferenceAssembly"/>). Answered from its placeholders, such a question would
    /// say that nothing uses, calls or creates a member, as if that were a fact about the library,
    /// or show a placeholder as a member's code. <paramref name="cannot"/> says what cannot be
    /// answered and <paramref name="instead"/> where to ask instead. The error does not name the
    /// file, which can share its name with the library's own build, as a publicized copy of an
    /// assembly does.
    /// </summary>
    public static ArgumentException ReferenceAssemblyError(string cannot, string instead) =>
        new("This assembly is a reference assembly, which holds a library's declarations without their code, " +
            $"so {cannot}; {instead}");

    /// <summary>
    /// Where to ask instead, in <see cref="ReferenceAssemblyError"/> for a question about a library's
    /// code: the library's own build, or the tools that read declarations alone.
    /// </summary>
    public const string AskForCodeElsewhere =
        "ask the build the library runs as. find_methods and list_members read declarations alone and answer here.";

    /// <summary>
    /// The line that ends an answer read from declarations alone on a reference assembly
    /// (<see cref="IsReferenceAssembly"/>), whose list can lack what the library holds outside its
    /// public API, which nothing else in the answer would show: a member that is not public, and
    /// any member of a type that is not public, since the tools filter a member by its own
    /// accessibility. Null on any other assembly.
    /// </summary>
    /// <remarks>
    /// What such an assembly leaves out depends on what wrote it. Measured on 2026-12-10: the C#
    /// compiler's reference assembly (.NET SDK 10.0.404) leaves out private members, and internal
    /// and private protected ones that are not virtual unless the assembly grants
    /// InternalsVisibleTo, and keeps virtual members, overrides, explicit interface
    /// implementations, nested and internal types and a struct's private fields; a .NET reference
    /// pack also leaves out the types that are not public, with the overrides and implementations
    /// they hold, and gives a struct a dummy field; a publicized copy carries the same mark and
    /// keeps every member, made public. One line serves every form, since "can" holds for each. A
    /// line by the form, read off the file, such as placeholder bodies for a compiler's and none
    /// for a publicized copy, would say exactly what is missing only if every tool that writes such
    /// files were measured; a copy without bodies that left out members would make it state a
    /// falsehood.
    /// </remarks>
    public string NotCheckedDeclarations => IsReferenceAssembly
        ? "Not checked: what lies outside the public API, which a reference assembly can leave out; " +
          "ask the build the library runs as"
        : null;

    /// <summary>
    /// The sentence that ends an error saying that a type, a namespace or a member of a name was
    /// not found in a reference assembly, as <see cref="NotCheckedDeclarations"/> ends an answer,
    /// since a misspelled name and one such an assembly left out read alike:
    /// <paramref name="assemblies"/> says which assembly is one, such as <c>This assembly is a
    /// reference assembly</c>.
    /// </summary>
    public static string LeftOutSentence(string assemblies) =>
        $"{assemblies}, which can leave out what lies outside the public API; ask the build the library runs as.";

    /// <summary>
    /// <see cref="LeftOutSentence"/> of this assembly, or null where it is no reference assembly
    /// (<see cref="IsReferenceAssembly"/>).
    /// </summary>
    public string NotFoundLeftOut => IsReferenceAssembly ? LeftOutSentence("This assembly is a reference assembly") : null;

    /// <summary>
    /// The settings every decompiler of the host writes with: C# 14, without primary constructors
    /// for classes and structs and without first-class span conversions.
    /// </summary>
    /// <remarks>
    /// C# 14 writes ref readonly parameters, a lambda's default values, params collections, inline
    /// array access, extension blocks and the field keyword as their source writes them, which an
    /// earlier version writes in the forms the compiler stores. The version is named rather than
    /// Latest, so that a library update cannot change every decompiled answer unmeasured. Primary
    /// constructors for classes and structs stay off, since the decompiler cannot tell one from an
    /// ordinary constructor that assigns fields and rewrites those too, in code written before
    /// C# 12. First-class span conversions stay off, since they write a call to AsSpan as a cast or
    /// drop it, which hides a call the code makes from the reader and from the decompiled text that
    /// <c>call_sites</c> counts against the IL; the check of which extension methods code can call
    /// on a type runs in a type system of its own with them on (<see cref="FitsExtension"/>). A
    /// call to a params array that the framework also offers as a params span is written with its
    /// array, which names the overload the code calls.
    /// The field keyword stays on although it writes a static auto-property with a setter and an
    /// initializer, in a class that declares a static constructor, over its backing field: such a
    /// property is rarer than one written with the keyword, and either way the backing field shows.
    /// AlwaysMoveInitializer, which would turn that store into an initializer, stays unset: the
    /// comparison's counts favored the keyword with it off.
    /// Library behavior, read in ICSharpCode.Decompiler 11.3.0.10298: C# 14 is the latest
    /// language version, SetLanguageVersion switches these features on from C# 12, 13 and 14, and
    /// with the field keyword on, a store to a static property's backing field in a static
    /// constructor keeps the field where it does not become an initializer
    /// (PatternStatementTransform.BuildOutsideReferenceIndex). The cases: LanguageVersionTests, for
    /// every feature named and the two left off; no fixture holds the field keyword's static
    /// auto-property.
    /// </remarks>
    private static DecompilerSettings CreateSettings() =>
        new(ICSharpCode.Decompiler.CSharp.LanguageVersion.CSharp14_0)
        {
            UsePrimaryConstructorSyntaxForNonRecordTypes = false,
            FirstClassSpanTypes = false,
        };

    /// <summary>
    /// The base classes of <paramref name="type"/>, or for an interface its base interfaces, that
    /// another assembly defines, read from the decompiler's type system, which holds every
    /// assembly the reference resolver found. See <see cref="TypeWalker.WalkExternalBaseTypes"/>.
    /// None for a type of another module.
    /// </summary>
    /// <remarks>
    /// Read without <c>_decompilerLock</c>: the type system builds what it is asked for lazily
    /// and publishes it through <c>LazyInit</c>, so reading it beside a decompilation is safe,
    /// and the caller's lease keeps the host from being disposed meanwhile.
    /// </remarks>
    public ExternalBases ReadExternalBases(ITypeDefinition type)
    {
        if (type.ParentModule != TypeSystem.MainModule)
            return ExternalBases.None;
        return TypeWalker.WalkExternalBaseTypes(DecompilerCounterpartOf(type));
    }

    /// <summary>
    /// Whether <paramref name="type"/>, a type of the inspected assembly, is an attribute class,
    /// read from the decompiler's type system, since a base class another assembly defines ends
    /// the walk in ILens's own. See <see cref="TypeWalker.DerivesFromAttribute"/>. Read without
    /// <c>_decompilerLock</c>, as <see cref="ReadExternalBases"/> is.
    /// </summary>
    public (bool Derives, UnreadBase Unread) DerivesFromAttribute(ITypeDefinition type) =>
        TypeWalker.DerivesFromAttribute(DecompilerCounterpartOf(type));

    /// <summary>
    /// The interface members that <paramref name="member"/>, a member of the inspected
    /// assembly, implements, by the rules of <see cref="InterfaceImplementations"/>, and the
    /// types that could not be read whose members the answer therefore leaves out: base types
    /// of its class, and those of a class below that can bind it by name
    /// (<see cref="InterfaceImplementations.Of"/>). Both are read from the decompiler's type
    /// system, since ILens's own knows the interfaces of other assemblies by name alone. Read
    /// without <c>_decompilerLock</c>, as <see cref="ReadExternalBases"/> is.
    /// </summary>
    public (IReadOnlyList<InterfaceImplementations.Found> Members, IReadOnlyList<UnreadBase> Unread)
        FindImplementedInterfaceMembers(IMember member) =>
        InterfaceImplementations.Of((IMember)_decompiler.TypeSystem.MainModule.ResolveEntity(member.MetadataToken));

    /// <summary>
    /// <see cref="FindImplementedInterfaceMembers"/> for <paramref name="member"/>, a member of
    /// another assembly as the decompiler's type system holds it: what it implements for a class
    /// of its own assembly, of the inspected one, or of the one that defines
    /// <paramref name="asked"/>, the type the question names, which can derive from the member's
    /// class; null where that type was not read.
    /// </summary>
    public (IReadOnlyList<InterfaceImplementations.Found> Members, IReadOnlyList<UnreadBase> Unread)
        FindInterfaceMembersImplementedElsewhere(IMember member, ITypeDefinition asked) =>
        InterfaceImplementations.Of(member,
            [_decompiler.TypeSystem.MainModule, .. asked is null ? [] : new[] { asked.ParentModule }]);

    /// <summary>
    /// True where code of the inspected assembly can name <paramref name="method"/>, a method the
    /// decompiler's type system holds: one the assembly defines, or one a member reference row of
    /// it resolves to, without which no instruction names another assembly's method. A method of a
    /// generic type counts where a row can name it with the type arguments <paramref name="method"/>
    /// is seen with: <c>IEquatable&lt;Guid&gt;.Equals</c> is not reached by a row for
    /// <c>IEquatable&lt;Version&gt;</c>. A method of a class that was not read has no definition to
    /// compare, since the type system makes one anew for each row that names it, so it is compared by
    /// its class's name and its parameters. Read without <c>_decompilerLock</c>, as
    /// <see cref="ReadExternalBases"/> is.
    /// </summary>
    public bool NamesMethod(IMethod method)
    {
        var module = _decompiler.TypeSystem.MainModule;
        var definition = (IMethod)method.MemberDefinition;
        return definition.ParentModule == module
            || MethodRowsByName[definition.Name].Any(row =>
                Decoding.OrNull(module, row, () => module.ResolveMethod(row, default)) is { } named
                && (named.MemberDefinition.Equals(definition) || BothUnread(named, definition))
                && CanBeSameType(named.DeclaringType, method.DeclaringType));
    }

    private static bool BothUnread(IMethod left, IMethod right) =>
        left.DeclaringTypeDefinition is null && right.DeclaringTypeDefinition is null
        && left.DeclaringType.GetDefinitionOrUnknown()?.ReflectionName is { } name
        && name == right.DeclaringType.GetDefinitionOrUnknown()?.ReflectionName
        && left.TypeParameters.Count == right.TypeParameters.Count
        && ParameterListComparer.Instance.Equals(left.Parameters, right.Parameters);

    /// <summary>
    /// False where two constructions of one generic type have a type argument that differs. One
    /// that names a type parameter can stand for any type, and one for a variant type parameter
    /// can be converted, as code calls <c>IEnumerable&lt;object&gt;</c>'s method on a list of strings.
    /// </summary>
    private static bool CanBeSameType(IType left, IType right)
    {
        var parameters = left.GetDefinition()?.TypeParameters ?? [];
        return left.TypeArguments.Count != right.TypeArguments.Count
            || left.TypeArguments.Zip(right.TypeArguments).Select((pair, index) =>
                    (pair.First, pair.Second, IsVariant: index < parameters.Count && parameters[index].Variance != VarianceModifier.Invariant))
                .All(argument => argument.IsVariant
                    || TypeWalker.NamesTypeParameter(argument.First) || TypeWalker.NamesTypeParameter(argument.Second)
                    // Compares the types as the runtime tells them apart, dynamic as object and nint as IntPtr.
                    || ParameterListComparer.Instance.Equals(
                        [new DefaultParameter(argument.First, "")], [new DefaultParameter(argument.Second, "")]));
    }

    /// <summary>
    /// The member reference rows that name a method, by the method's name. A race between
    /// concurrent readers costs at most a second table.
    /// </summary>
    private ILookup<string, MemberReferenceHandle> MethodRowsByName => _methodRowsByName ??= ReadMethodRows();
    private ILookup<string, MemberReferenceHandle> _methodRowsByName;

    private ILookup<string, MemberReferenceHandle> ReadMethodRows()
    {
        var metadata = _peFile.Metadata;
        return metadata.MemberReferences
            .Select(row => (Row: row, Name: Decoding.OrNull(() =>
                metadata.GetMemberReference(row) is var reference && reference.GetKind() == MemberReferenceKind.Method
                    ? metadata.GetString(reference.Name)
                    : null)))
            .Where(entry => entry.Name is not null)
            .ToLookup(entry => entry.Name, entry => entry.Row, StringComparer.Ordinal);
    }

    /// <summary>
    /// The members that implement <paramref name="interfaceMember"/>, a member of an interface
    /// the inspected assembly defines, for a class of this assembly, by the rules of
    /// <see cref="InterfaceImplementations"/>, and the base classes that could not be read
    /// where a class's implementation was not found below them. Read from the decompiler's
    /// type system, since a class can implement the member through a member it inherits from a
    /// class of another assembly. Read without <c>_decompilerLock</c>, as
    /// <see cref="ReadExternalBases"/> is.
    /// </summary>
    /// <remarks>
    /// ILSpyX's three "Implemented By" analyzers are not asked. They list every member of a
    /// type below the interface that has the asked member's name and parameters, whether or
    /// not the interface member is bound to it, leave out a member a class inherits from a
    /// base class without the interface, and look at no accessor.
    /// </remarks>
    public (IReadOnlyList<InterfaceImplementations.Found> Members, IReadOnlyList<UnreadBase> Unread)
        FindImplementations(IMember interfaceMember)
    {
        var counterpart = (IMember)_decompiler.TypeSystem.MainModule.ResolveEntity(interfaceMember.MetadataToken);
        return InterfaceImplementations.ImplementersOf(counterpart);
    }

    /// <summary>
    /// The libraries this assembly's references or its forward name for <paramref name="type"/>, a
    /// type of another assembly that was not read, each as the decompiler's type system holds it
    /// (<see cref="UnreadLibrary"/>). Read without <c>_decompilerLock</c>, as
    /// <see cref="ReadExternalBases"/> is.
    /// </summary>
    public IReadOnlyList<UnreadLibrary> UnreadLibrariesOf(FullTypeName type) =>
        UnreadLibrary.Of(_decompiler.TypeSystem, _peFile, type);

    /// <summary>
    /// The libraries the member reference rows <paramref name="method"/> was read from name for
    /// <paramref name="type"/>, apart: those the type system does not find the class through
    /// (<see cref="UnreadLibrary"/>), and whether it finds it through any. Null where the scans
    /// recorded no row for the method or none names an assembly (<see cref="CallRows"/>). Read
    /// without <c>_decompilerLock</c>, as <see cref="ReadExternalBases"/> is.
    /// </summary>
    public (IReadOnlyList<UnreadLibrary> Unread, bool Found)? LibrariesOfCalls(FullTypeName type, IMethod method) =>
        _calls.Of(method) is { } rows ? UnreadLibrary.OfCalls(_decompiler.TypeSystem, _peFile, type, rows) : null;

    /// <summary>
    /// A type another assembly defines, as the decompiler's type system reads it from the
    /// assemblies the reference resolver found: the first of <paramref name="typeNames"/> one of
    /// them defines, or null when none does. The stand-in core types the decompiler adds for a
    /// core library it did not find have no members and do not count. Read without
    /// <c>_decompilerLock</c>, as <see cref="ReadExternalBases"/> is.
    /// </summary>
    public ITypeDefinition FindExternalType(IReadOnlyList<FullTypeName> typeNames) =>
        typeNames
            .Select(typeName => _decompiler.TypeSystem.FindType(typeName).GetDefinition())
            .FirstOrDefault(found => found is { ParentModule: MetadataModule });

    /// <summary>
    /// Those of <paramref name="assemblies"/>, assembly names as the disassembly writes them before
    /// a type, that this assembly references and that the reference search did not load, each as
    /// an answer names a library, <c>Name, Version=…</c>, in the order of the references. The
    /// decompiler writes a type of such a library as unknown, and a value of its enums as a
    /// number.
    /// </summary>
    /// <remarks>
    /// Library behavior, read in ICSharpCode.Decompiler 11.3.0.10298: the decompiler's type system
    /// holds a MetadataModule for each reference the search loaded and none for one it did not,
    /// and the decompiler writes such a reference's types as unknown and its enum values as numbers.
    /// It also asks the reference search for the references of every library it loaded, and of
    /// theirs, into ReferenceClosure, which nothing in the decompiler reads; the modules come from
    /// the first round alone. That costs ILens the files the search loads for them: four calls on
    /// ICSharpCode.ILSpyX.dll and ILens.dll of the Release build folder loaded 92 more
    /// libraries and ended at 140 MB of private bytes against 116 MB with 11.2, on 2026-12-22. The
    /// case: CSharpVerdictTests.ABuildThatLacksALibraryItsCodeUses_KeepsBodies_AndTheAnswersNameTheLibrary.
    /// </remarks>
    public IReadOnlyList<string> NotLoaded(IReadOnlySet<string> assemblies)
    {
        var metadata = _peFile.Metadata;
        var loaded = _decompiler.TypeSystem.Modules.OfType<MetadataModule>()
            .Select(module => module.AssemblyName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var notLoaded = new List<string>();
        foreach (var handle in metadata.AssemblyReferences)
        {
            var reference = metadata.GetAssemblyReference(handle);
            var name = metadata.GetString(reference.Name);
            if (assemblies.Contains(name) && !loaded.Contains(name))
                notLoaded.Add(SymbolResolver.FormatAssembly(name, reference.Version));
        }
        return notLoaded;
    }

    /// <summary>
    /// The class <paramref name="typeName"/> names in the decompiler's type system, which holds
    /// this assembly and the assemblies the reference resolver found: the one class of that full
    /// name among them, or among the assemblies named <paramref name="assemblyName"/> where that is
    /// given. An assembly that forwards the name, as netstandard and System.Runtime forward the
    /// framework's classes to System.Private.CoreLib, leads to the class it forwards to, which
    /// counts once however many assemblies lead to it. Null where none or several define it, since
    /// which one code that names a class by text reaches depends on the order the runtime loaded
    /// them in. The stand-in core types the decompiler adds for a core library it did not find do
    /// not count. Read without <c>_decompilerLock</c>, as <see cref="ReadExternalBases"/> is.
    /// </summary>
    /// <remarks>
    /// Library behavior, read in ICSharpCode.Decompiler 11.3.0.10298: MetadataModule.GetTypeDefinition
    /// follows a type forwarder and gives the object the module it forwards to gives, so one class is
    /// one object however many modules lead to it, while two classes of one name are two. The case:
    /// a .NET Standard mod's TypeByName of List`1, System.Environment or System.Int32, which
    /// netstandard, System.Runtime or System.Collections and System.Private.CoreLib answer with one
    /// object, beside a System.Runtime.CompilerServices.IsExternalInit the mod defines itself, which
    /// stays a second class beside the framework's; measured with a diagnostic line, since the
    /// lines read alike whether the class is found or not.
    /// </remarks>
    public ITypeDefinition FindTypeNamed(FullTypeName typeName, string assemblyName) =>
        _decompiler.TypeSystem.Modules
            .OfType<MetadataModule>()
            .Where(module => assemblyName is null || string.Equals(module.AssemblyName, assemblyName, StringComparison.OrdinalIgnoreCase))
            .Select(module => module.GetTypeDefinition(typeName))
            .Where(found => found is not null)
            .Distinct<ITypeDefinition>(ReferenceEqualityComparer.Instance)
            .Take(2)
            .ToList() is [var only] ? only : null;

    /// <summary>
    /// The members of a type this assembly only references, as its references name them: the
    /// rows that name a member of the type, and the fields and properties the assembly's
    /// attributes set on it by name.
    /// </summary>
    public (IReadOnlyList<TypeUsageScanner.ReferencedMember> Members, IReadOnlyList<string> SetByName)
        ReferencedMembersOf(SymbolResolver.ExternalTypeName type) =>
        ScanReferences(type, scan => (scan.ReferencedMembers(),
            (IReadOnlyList<string>)[.. scan.MembersSetByName().Select(member => member.Name)]));

    /// <summary>A type of the inspected assembly as the decompiler's type system sees it.</summary>
    private ITypeDefinition DecompilerCounterpartOf(ITypeDefinition type) =>
        _decompiler.TypeSystem.MainModule.GetDefinition((TypeDefinitionHandle)type.MetadataToken);

    /// <summary>
    /// Whether code can call <paramref name="method"/>, an extension method of the inspected
    /// assembly, on <paramref name="type"/>, by C#'s rule as the decompiler checks it: the
    /// method's type arguments are inferred from the type, each one inferred has to meet its
    /// constraints, and the type has to convert to the receiver by identity, reference or boxing,
    /// or, as C# 14 converts an array of one dimension, to a span. A receiver passed by ref takes
    /// the caller's variable itself, so C# converts nothing to it, which the decompiler's rule does
    /// not check, and the type has to be the receiver's. The type is one of the inspected assembly,
    /// or one the decompiler's type system already holds, such as another library's type or an
    /// array built there. Read without <c>_decompilerLock</c>, as <see cref="ReadExternalBases"/> is.
    /// </summary>
    /// <remarks>
    /// The check runs in a decompiler's type system, which reads the base classes and interfaces
    /// other libraries define. ILens's own knows a type of another assembly by name alone, and two
    /// such types never convert to each other there. It is a type system of its own, built with
    /// first-class span conversions (<see cref="BuildSpanTypeSystem"/>), so that the rule converts
    /// an array of one dimension to Span&lt;T&gt; of its element and to ReadOnlySpan&lt;T&gt; of a
    /// type its element converts to by identity or reference, as C# 14 does for a receiver, while
    /// the decompiled text keeps the host's settings, which leave them off
    /// (<see cref="CreateSettings"/>). The decompiler's rule takes unmanaged for struct, fits a ref
    /// struct to a method without constraints, which C# does not, leaves a type parameter the
    /// receiver does not name unbound, so a constraint naming one fails, and fits a generic type
    /// asked without type arguments only where every construction of it fits.
    /// Library behavior, read in ICSharpCode.Decompiler 11.3.0.10298: CSharpConversions'
    /// IsImplicitSpanConversion and TypeInference's span rules ask the compilation's
    /// TypeSystemOptions for FirstClassSpanTypes, which DecompilerTypeSystem takes from the
    /// settings it is built with, while CallBuilder writes AsSpan away by the settings' own
    /// FirstClassSpanTypes; and CSharpResolver.IsEligibleExtensionMethod reads a receiver passed
    /// by reference as the type it refers to, whatever its keyword, where the C# 14 compiler
    /// converts an array to a span passed by in or ref readonly and to none passed by ref or
    /// scoped ref. The case: ArrayExtensionTests, through the arrays of ModernUser's
    /// SpanExtensions, whose Read takes its span by ref and Peek by in.
    /// </remarks>
    public bool FitsExtension(IType type, IMethod method)
    {
        var typeSystem = _spanTypeSystem.Value;
        var extension = (IMethod)typeSystem.MainModule.ResolveEntity(method.MetadataToken);
        if (Counterpart(type, typeSystem) is not { } counterpart)
            return false;
        // A block's static member is reached through a type's name, which no conversion to a span
        // applies to: C# takes it through a type that is the receiver or derives from it, as
        // Circle.Unit() for a block for IShape, and through a type that satisfies the constraints of
        // a receiver that is a type parameter, read with the type in that parameter's place
        // (measured on 2026-12-11 with SDK 10.0.404).
        // Library behavior, read in ICSharpCode.Decompiler 11.3.0.10298: OverloadResolution's
        // public ValidateConstraints checks a type argument against a type parameter's constraints
        // with the substitution given. The case: Decompile_ThroughTheExtendedType_NamesWhatABlockHolds
        // in ExtensionBlockTests, whose Least<T>() for any struct Gauge does not fit.
        if (TypeWalker.BlockMemberOf(extension) is { ExtensionMember.IsStatic: true })
            return TypeWalker.ExtendedType(extension) switch
            {
                ITypeParameter parameter => ICSharpCode.Decompiler.CSharp.Resolver.OverloadResolution.ValidateConstraints(
                    parameter, counterpart, new TypeParameterSubstitution(null,
                        extension.TypeParameters.Select(other => other.Index == parameter.Index ? counterpart : (IType)other).ToList())),
                var blockReceiver => blockReceiver.GetDefinition() is { } receiverDefinition
                    && Decoding.Walked(counterpart.GetAllBaseTypes()).Any(baseType => receiverDefinition.Equals(baseType.GetDefinition())),
            };
        // C# 14 converts a string to ReadOnlySpan<char> for a receiver. It infers no type argument
        // from the string, but a generic method takes it from its other arguments or as written,
        // so a method for a read-only span is checked against ReadOnlySpan<char> (measured on
        // 2026-12-10 with SDK 10.0.404: called on a string, ContainsAny<T>(ReadOnlySpan<T>, T, T)
        // compiles, Weigh<T>(ReadOnlySpan<T>) with <char> written, and one for Span<char> does not).
        // A receiver passed by ref is compared with the string itself below, which no span equals,
        // since C# converts nothing to such a receiver.
        var receives = counterpart.IsKnownType(KnownTypeCode.String)
            && TypeWalker.ExtendedType(extension).IsKnownType(KnownTypeCode.ReadOnlySpanOfT)
            ? new ParameterizedType(typeSystem.FindType(KnownTypeCode.ReadOnlySpanOfT).GetDefinition(),
                [typeSystem.FindType(KnownTypeCode.Char)])
            : counterpart;
        if (!ICSharpCode.Decompiler.CSharp.Resolver.CSharpResolver.IsEligibleExtensionMethod(
                receives, extension, useTypeInference: true, out var inferred))
            return false;
        if (ParameterPassing.Of(extension.Parameters[0]) is not { ByReference: true, ReadOnly: false })
            return true;
        var receiver = TypeWalker.ExtendedType(extension);
        return (inferred is null ? receiver : receiver.AcceptVisitor(new TypeParameterSubstitution(null, inferred)))
            .Equals(counterpart);
    }

    /// <summary>
    /// The type system <see cref="FitsExtension"/> checks in: this assembly and the files the host's
    /// decompiler holds for its references (<see cref="LoadedReferences"/>), so that it opens and
    /// reads nothing, built with the host's settings and first-class span conversions on.
    /// </summary>
    private DecompilerTypeSystem BuildSpanTypeSystem()
    {
        var settings = CreateSettings();
        settings.FirstClassSpanTypes = true;
        return new DecompilerTypeSystem(_peFile, new LoadedReferences(_decompiler.TypeSystem), settings);
    }

    /// <summary>
    /// <paramref name="type"/>, read in ILens's own type system or the host decompiler's, as
    /// <paramref name="target"/> holds it, a type system over the same files: a definition of this
    /// assembly by its handle, one of another by its module's file and handle, and an array or a
    /// construction rebuilt there from its parts. A type whose library was not loaded stays as it
    /// is, known by name alone. Null for a type of any other kind, which neither a question
    /// through an array nor one through a type's name brings, and for a definition whose module
    /// <paramref name="target"/> does not hold.
    /// </summary>
    private static IType Counterpart(IType type, ICompilation target) => type switch
    {
        ITypeDefinition { ParentModule: MetadataModule module } definition =>
            (module == definition.Compilation.MainModule
                ? (MetadataModule)target.MainModule
                : target.Modules.OfType<MetadataModule>().FirstOrDefault(candidate => candidate.MetadataFile == module.MetadataFile))
            ?.GetDefinition((TypeDefinitionHandle)definition.MetadataToken),
        // A stand-in core type the decompiler adds for a core library it did not find, which the
        // target adds as well.
        ITypeDefinition standIn => target.FindType(standIn.FullTypeName) as ITypeDefinition,
        ArrayType array => Counterpart(array.ElementType, target) is { } element
            ? new ArrayType(target, element, array.Dimensions, array.Nullability)
            : null,
        ParameterizedType constructed =>
            Counterpart(constructed.GenericType, target) is { } generic
            && constructed.TypeArguments.Select(argument => Counterpart(argument, target)).ToList() is var arguments
            && arguments.TrueForAll(argument => argument is not null)
                ? new ParameterizedType(generic, arguments)
                : null,
        UnknownType => type,
        _ => null,
    };

    /// <summary>
    /// The field <paramref name="name"/> of a type another assembly defines, as the decompiler's
    /// type system reads it from the assemblies the reference resolver found. The type is the
    /// first of <paramref name="typeNames"/> one of them defines, and <c>TypeFound</c> is false
    /// when none does; the stand-in core types the decompiler adds for a core library it did not
    /// find have no members and do not count. The type's own field comes before one a base type
    /// of its assembly declares, which it hides, as in C#. Read without <c>_decompilerLock</c>,
    /// as <see cref="ReadExternalBases"/> is.
    /// </summary>
    public (bool TypeFound, IField Field) FindDeclaredField(IReadOnlyList<FullTypeName> typeNames, string name)
    {
        if (FindExternalType(typeNames) is not { } definition)
            return (false, null);
        return (true, TypeWalker.WalkBaseTypes(definition).Prepend(definition)
            .Select(level => level.Fields.FirstOrDefault(field => field.Name == name))
            .FirstOrDefault(field => field is not null));
    }

    /// <summary>
    /// Decompile a top-level type to full C# source, with its using lines and namespace.
    /// Thread-safe. A nested type goes to <see cref="DecompileNestedType"/>, since ILSpy's
    /// DecompileType decompiles the outermost type of the name it is given. A type the decompiler
    /// writes no declaration for comes as <see cref="DecompileTopLevelType"/> says, under a
    /// comment that names it, since that declaration stands without its namespace.
    /// </summary>
    public string DecompileType(ITypeDefinition type)
    {
        lock (_decompilerLock)
        {
            var (tree, alone) = DecompileTopLevelType(_decompiler, type);
            var code = Write(tree);
            return alone ? $"// {ReferenceFormatter.FormatTypeName(type)}\n{code}" : code;
        }
    }

    /// <summary>
    /// A writer for decompiled or disassembled code that ends each line with a line feed alone,
    /// as ILens writes its own lines, where a StringWriter's own line end is the platform's, a
    /// carriage return and a line feed on Windows. Every writer of code that spans lines goes
    /// through it, so that no answer mixes two line ends; code written as one line, such as a
    /// call's argument or a constant, comes from AstNode.ToString and folds its line ends.
    /// </summary>
    /// <remarks>
    /// Library behavior, read in ICSharpCode.Decompiler 11.3.0.10298: TextWriterTokenWriter and
    /// PlainTextOutput end a line through the writer's WriteLine, so its NewLine decides. A
    /// comment's own text is written with a carriage return, a line feed, U+0085, U+2028, U+2029
    /// and an escape character escaped in a line comment, and with an escape character and the
    /// end of a block comment escaped in a block comment, so it ends no line of its own.
    /// DecompileAsString makes a StringWriter of its own, so it is not used. The case: LineEndTests, and the raw comparison of 3,155 answers on
    /// 2026-11-08 that found no carriage return left.
    /// </remarks>
    internal static StringWriter CodeWriter() => new() { NewLine = "\n" };

    /// <summary>A tree written as C#, through <see cref="CodeWriter"/>.</summary>
    private string Write(SyntaxTree tree)
    {
        var writer = CodeWriter();
        tree.AcceptVisitor(new CSharpOutputVisitor(writer, _settings.CSharpFormattingOptions));
        return writer.ToString();
    }

    /// <summary>
    /// The tree of a top-level type: with its namespace through ILSpy's DecompileType, or, where
    /// that writes no declaration at all, the type alone through its handle (<c>Alone</c> true).
    /// The decompiler writes none for the class that holds the compiler's helpers,
    /// <c>&lt;PrivateImplementationDetails&gt;</c>, for an anonymous type, and for a
    /// <c>&lt;Module&gt;</c> without members, which then reads as an empty class rather than as
    /// an empty answer.
    /// </summary>
    /// <remarks>
    /// Library behavior, read in ICSharpCode.Decompiler 11.3.0.10298: DoDecompileTypes, behind
    /// DecompileType, leaves out a type MemberIsHidden hides and a <c>&lt;Module&gt;</c> without
    /// members, and Decompile with the type's handle writes it through DoDecompile without that
    /// check and without its namespace. DoDecompile still leaves out the members MemberIsHidden
    /// hides, among them, with ArrayInitializers on, the fields of a class named
    /// <c>&lt;PrivateImplementationDetails&gt;</c> that are named <c>__StaticArrayInit</c> or
    /// <c>$$method</c>, or typed as a top-level <c>__StaticArrayInit</c> struct, which older
    /// compilers write, so that class alone is written with ArrayInitializers off
    /// (<see cref="AloneDecompiler"/>); Roslyn's hash-named fields of a nested struct's type are
    /// written either way. The cases: AHiddenTopLevelType_IsDecompiledAsTheCompilerGeneratedIt,
    /// AnOlderCompilersHelperClass_ComesWithEachOfItsFields and
    /// ATopLevelDelegate_ComesWithItsNamespace in NestedTypeTests, and
    /// AHiddenTopLevelType_IsSearched in SearchCodeTests.
    /// </remarks>
    internal static (SyntaxTree Tree, bool Alone) DecompileTopLevelType(CSharpDecompiler decompiler, ITypeDefinition type)
    {
        var tree = decompiler.DecompileType(type.FullTypeName);
        // A delegate is a DelegateDeclaration, no TypeDeclaration; both are entity declarations.
        if (tree.Descendants.OfType<EntityDeclaration>().Any())
            return (tree, false);
        return (AloneDecompiler(decompiler, type).Decompile(type.MetadataToken), true);
    }

    /// <summary>
    /// The decompiler that writes <paramref name="type"/> alone: <paramref name="decompiler"/>,
    /// or for a class named <c>&lt;PrivateImplementationDetails&gt;</c> one over the same type
    /// system with the settings <see cref="CreateSettings"/> gives, which the host's decompiler and
    /// search_code's pass both write with, but ArrayInitializers off, which writes every field the
    /// class holds, and with the cancellation of <paramref name="decompiler"/>, which search_code's
    /// time limit stops. The setting folds such fields into the code that uses them, elsewhere in
    /// the assembly, where the host's decompiler keeps it on.
    /// </summary>
    private static CSharpDecompiler AloneDecompiler(CSharpDecompiler decompiler, ITypeDefinition type)
    {
        if (!type.Name.StartsWith("<PrivateImplementationDetails>", StringComparison.Ordinal))
            return decompiler;
        var settings = CreateSettings();
        settings.ArrayInitializers = false;
        return DecompilerSteps.AddTo(new CSharpDecompiler((DecompilerTypeSystem)decompiler.TypeSystem, settings)
        {
            CancellationToken = decompiler.CancellationToken,
        });
    }

    /// <summary>
    /// Decompile a nested type to C# on its own, with the using lines it needs and without the
    /// types around it. A nested type the decompiler writes into a method of the type around it,
    /// such as a lambda's class or an iterator's state machine, comes out as the compiler
    /// generated it. Thread-safe.
    /// </summary>
    /// <remarks>
    /// Library behavior, read in ICSharpCode.Decompiler 11.3.0.10298: DecompileType
    /// decompiles the outermost type of the name it is given, through
    /// DoDecompileTypes, which leaves out a type MemberIsHidden hides; Decompile with a type's
    /// handle decompiles that type alone through DoDecompile, without that check. Alone, the
    /// declaration lacks the new modifier that SetNewModifier gives a nested type only from
    /// DoDecompile of its declaring type, and a name that is ambiguous among the outer type's
    /// using lines is written short. Both are kept: copying ILSpy's private SetNewModifier rule
    /// would bind ILens to it for a handful of cases, cutting the declaration out of the declaring
    /// type's tree would cost that type's decompile on every call, and hiding without the
    /// modifier is still C#. The cases: ANestedType_IsDecompiledOnItsOwn and
    /// ATypeTheDecompilerFoldsIntoAMethod_IsDecompiledAsTheCompilerGeneratedIt in NestedTypeTests,
    /// and for the new modifier MonoMod.Core.Interop.CoreCLR.V100.ICorJitInfoVtable in Harmony
    /// 2.4.3.
    /// </remarks>
    public string DecompileNestedType(ITypeDefinition type)
    {
        lock (_decompilerLock)
        {
            return Write(_decompiler.Decompile(type.MetadataToken));
        }
    }

    /// <summary>
    /// The C# of the code the decompiler writes apart from <paramref name="method"/>
    /// (<see cref="CompilerGeneratedFilter.IsShownApart"/>), each part after a line naming it, as
    /// the IL view of compare names the generated methods it compares with the method: F#'s
    /// lambdas, closures, sequence, task and object expressions and inner functions, and the copy
    /// of a method's code Burst keeps. Empty for other code, whose lambdas and state machines the
    /// decompiler writes into the method. decompile shows it after the method, and compare's C#
    /// view after each build's method. Thread-safe.
    /// </summary>
    /// <remarks>
    /// The line naming a part keeps the line of the source F# names it after, as the function's
    /// own C# does where it names the class: compare's C# view shows the code as the decompiler
    /// writes it and sets no counter aside, while whether the method changed is read from its IL
    /// with the counters set aside (<see cref="GeneratedNameNormalizer"/>). A part shown in the
    /// method's place, <paramref name="shownInstead"/>, as compare shows the copy Burst keeps for a
    /// method whose own code only calls Burst's wrapper, is not shown again.
    /// </remarks>
    public string CodeShownApart(IMethod method, IMethod shownInstead = null) => CodeShownApart([method], shownInstead);

    /// <summary>
    /// <see cref="CodeShownApart(IMethod, IMethod)"/> for the accessors of a property or event, in
    /// their order, each part once where two accessors lead to it.
    /// </summary>
    public string CodeShownApart(IEnumerable<IMethod> methods, IMethod shownInstead = null)
    {
        var text = new StringBuilder();
        var shown = new HashSet<EntityHandle>();
        foreach (var part in methods.Where(method => method is not null)
            .SelectMany(method => MethodParts(method).Skip(1)).Where(CompilerGeneratedFilter.IsShownApart))
        {
            if (shownInstead is not null && part.MetadataToken == shownInstead.MetadataToken
                || !shown.Add(part.MetadataToken))
                continue;
            text.Append("\n// Generated: ").Append(ReferenceFormatter.FormatMethodReference(part)).Append('\n')
                .Append(DecompileMethod(part));
        }
        return text.ToString();
    }

    /// <summary>
    /// Decompile a single method to C# source. Thread-safe.
    /// </summary>
    /// <remarks>
    /// An accessor is written as its part of the declaration of the property, indexer or event
    /// that owns it, decompiled whole, so that it reads as that declaration reads: with the
    /// <c>field</c> keyword, or as <c>get;</c> of an auto-property, rather than with the backing
    /// field's name, which no C# can write. <see cref="BareAccessorWriter"/> writes that
    /// declaration as the accessor alone. Where the declaration holds no accessor of that kind,
    /// as a field-like event or a property written with <c>=&gt;</c> does, the accessor is
    /// decompiled on its own: it comes back as a bare <see cref="Accessor"/> node, which is put
    /// into the slot its kind names, of a property or event declaration written the same way.
    /// Library behavior, read in ICSharpCode.Decompiler 11.3.0.10298: the output visitor writes
    /// an accessor's keyword (get, set, init, add, remove) from the slot the node holds in its
    /// property or event, not from its kind, so a bare one prints as its modifiers and body alone;
    /// the transforms that write <c>field</c> and an auto-property run on a whole property
    /// declaration, which an accessor decompiled on its own never reaches; the visitor writes an
    /// accessor without a body as <c>get; </c>, with a space and no line end, for the accessor it
    /// expects to follow; it writes a struct property's <c>readonly</c> on the declaration
    /// that holds both accessors, not on the getter; and it writes <c>extern</c> on a property or
    /// event only where none of its accessors has a body, and on a method decompiled alone
    /// where that method has none, neither of them abstract or an interface's. The cases:
    /// decompile of get_ThrowOnAssemblyResolveErrors in DecompilerAssemblyTests, and
    /// AccessorTests, with ExternAccessorAssembly for <c>extern</c>.
    /// </remarks>
    public string DecompileMethod(IMethod method)
    {
        lock (_decompilerLock)
        {
            if (OwnersAccessor(method) is var (ownerTree, owner, part))
            {
                var ownerWriter = CodeWriter();
                ownerTree.AcceptVisitor(new BareAccessorWriter(ownerWriter, _settings.CSharpFormattingOptions,
                    new Dictionary<EntityDeclaration, Accessor> { [owner] = part }));
                // An auto-property's accessor, get; or set;, is written for a line that goes on
                // with the next accessor: with a space after it and no line end.
                var text = ownerWriter.ToString();
                return text.EndsWith('\n') ? text : text.TrimEnd(' ') + "\n";
            }

            var tree = _decompiler.Decompile(method.MetadataToken);
            var holders = new Dictionary<EntityDeclaration, Accessor>();
            foreach (var accessor in tree.Members.OfType<Accessor>().ToList())
            {
                EntityDeclaration holder = accessor.Kind switch
                {
                    AccessorKind.Getter or AccessorKind.Setter or AccessorKind.Init => new PropertyDeclaration(),
                    AccessorKind.Adder or AccessorKind.Remover => new CustomEventDeclaration(),
                    _ => null,
                };
                if (holder is null)
                    continue;
                accessor.ReplaceWith(holder);
                switch (holder)
                {
                    case PropertyDeclaration property when accessor.Kind == AccessorKind.Getter:
                        property.Getter = accessor;
                        break;
                    case PropertyDeclaration property:
                        property.Setter = accessor;
                        break;
                    case CustomEventDeclaration customEvent when accessor.Kind == AccessorKind.Adder:
                        customEvent.AddAccessor = accessor;
                        break;
                    case CustomEventDeclaration customEvent:
                        customEvent.RemoveAccessor = accessor;
                        break;
                }
                holders.Add(holder, accessor);
            }

            var writer = CodeWriter();
            tree.AcceptVisitor(new BareAccessorWriter(writer, _settings.CSharpFormattingOptions, holders));
            return writer.ToString();
        }
    }

    /// <summary>
    /// The declaration of the property, indexer or event that owns <paramref name="method"/>,
    /// decompiled whole, and the accessor of it that the method is; null where the method is no
    /// accessor or the declaration holds no accessor of its kind.
    /// </summary>
    private (SyntaxTree Tree, EntityDeclaration Owner, Accessor Part)? OwnersAccessor(IMethod method)
    {
        if (method.AccessorOwner is not (IProperty or IEvent) || method.AccessorOwner.MetadataToken.IsNil)
            return null;
        var tree = _decompiler.Decompile(method.AccessorOwner.MetadataToken);
        foreach (var declaration in tree.Descendants.OfType<EntityDeclaration>())
        {
            var part = (declaration, method.AccessorKind) switch
            {
                (PropertyDeclaration property, System.Reflection.MethodSemanticsAttributes.Getter) => property.Getter,
                (PropertyDeclaration property, System.Reflection.MethodSemanticsAttributes.Setter) => property.Setter,
                (IndexerDeclaration indexer, System.Reflection.MethodSemanticsAttributes.Getter) => indexer.Getter,
                (IndexerDeclaration indexer, System.Reflection.MethodSemanticsAttributes.Setter) => indexer.Setter,
                (CustomEventDeclaration customEvent, System.Reflection.MethodSemanticsAttributes.Adder) => customEvent.AddAccessor,
                (CustomEventDeclaration customEvent, System.Reflection.MethodSemanticsAttributes.Remover) => customEvent.RemoveAccessor,
                _ => null,
            };
            if (part is null)
                continue;
            // A readonly struct member's readonly stands on the declaration that holds both
            // accessors; the accessor written alone carries it.
            if (declaration.Modifiers.HasFlag(Modifiers.Readonly))
                part.Modifiers |= Modifiers.Readonly;
            // An accessor without a body, such as an engine's internal call, is extern, as a method
            // decompiled alone is; ILSpy writes extern on the declaration only where no accessor
            // has a body.
            if (!method.HasBody && !method.IsAbstract && method.DeclaringType.Kind != TypeKind.Interface)
                part.Modifiers |= Modifiers.Extern;
            return (tree, declaration, part);
        }
        return null;
    }

    /// <summary>
    /// Writes a tree as <see cref="CSharpOutputVisitor"/> does, except each declaration of
    /// <paramref name="holders"/>, which is written as the one accessor it maps to
    /// (<see cref="DecompileMethod"/>).
    /// </summary>
    private sealed class BareAccessorWriter(
        TextWriter writer, CSharpFormattingOptions options, IReadOnlyDictionary<EntityDeclaration, Accessor> holders)
        : CSharpOutputVisitor(writer, options)
    {
        public override void VisitPropertyDeclaration(PropertyDeclaration declaration)
        {
            if (holders.TryGetValue(declaration, out var accessor))
                accessor.AcceptVisitor(this);
            else
                base.VisitPropertyDeclaration(declaration);
        }

        public override void VisitIndexerDeclaration(IndexerDeclaration declaration)
        {
            if (holders.TryGetValue(declaration, out var accessor))
                accessor.AcceptVisitor(this);
            else
                base.VisitIndexerDeclaration(declaration);
        }

        public override void VisitCustomEventDeclaration(CustomEventDeclaration declaration)
        {
            if (holders.TryGetValue(declaration, out var accessor))
                accessor.AcceptVisitor(this);
            else
                base.VisitCustomEventDeclaration(declaration);
        }
    }

    /// <summary>
    /// Decompile a property to its full C# declaration (signature plus both accessor
    /// bodies). Thread-safe. ILSpy's decompiler accepts any entity handle, so the
    /// property's metadata token decompiles to the whole declaration, <c>{ get; set; }</c>
    /// included.
    /// </summary>
    public string DecompileProperty(IProperty property)
    {
        lock (_decompilerLock)
        {
            return Write(_decompiler.Decompile(property.MetadataToken));
        }
    }

    /// <summary>
    /// Decompile an event to its full C# declaration (signature plus add/remove
    /// accessor bodies). Thread-safe. See <see cref="DecompileProperty"/> for the
    /// shared entity-handle path through ILSpy.
    /// </summary>
    public string DecompileEvent(IEvent @event)
    {
        lock (_decompilerLock)
        {
            return Write(_decompiler.Decompile(@event.MetadataToken));
        }
    }

    /// <summary>
    /// Decompile a field to its C# declaration, with the initializer the compiler moved into
    /// the constructors. Thread-safe.
    /// </summary>
    /// <remarks>
    /// The decompiler moves an assignment at the start of a constructor back into the field's
    /// declaration only when it decompiles the constructors beside the fields, and it stops at
    /// the first assignment to a field it does not see. So every field and constructor of the
    /// field's kind, static or instance, is decompiled, as ILSpy's own field view does. A third
    /// decompiler, sharing the first one's type system, then removes every declaration but the
    /// field's right after the initializers have moved, before the using declarations are
    /// collected, so those name what the field needs rather than what the constructors do.
    /// </remarks>
    public string DecompileField(IField field)
    {
        lock (_decompilerLock)
        {
            if (_fieldDecompiler is null)
            {
                var decompiler = DecompilerSteps.AddTo(
                    new CSharpDecompiler((DecompilerTypeSystem)_decompiler.TypeSystem, CreateSettings()));
                var initializers = decompiler.AstTransforms
                    .ToList()
                    .FindIndex(transform => transform is TransformFieldAndConstructorInitializers);
                if (initializers < 0)
                    throw new InvalidOperationException(
                        "ILSpy no longer moves field initializers in a transform of its own, so a field " +
                        "cannot be decompiled with its initializer.");
                decompiler.AstTransforms.Insert(initializers + 1, _keepOneField);
                _fieldDecompiler = decompiler;
            }

            var type = field.DeclaringTypeDefinition;
            var handles = type.Fields.Where(f => f.IsStatic == field.IsStatic).Select(f => f.MetadataToken)
                .Concat(type.DeclaredMethods().Where(m => m.IsConstructor && m.IsStatic == field.IsStatic).Select(m => m.MetadataToken))
                .ToList();
            _keepOneField.Field = field.MetadataToken;
            return Write(_fieldDecompiler.Decompile(handles));
        }
    }

    /// <summary>
    /// The step of <see cref="DecompileField"/>'s decompiler that removes every top-level
    /// declaration but <see cref="Field"/>'s.
    /// </summary>
    private sealed class KeepOneField : IAstTransform
    {
        public EntityHandle Field { get; set; }  // set under _decompilerLock before each run

        public void Run(AstNode rootNode, TransformContext context)
        {
            foreach (var declaration in rootNode.Children.OfType<EntityDeclaration>().ToList())
            {
                if (declaration.GetSymbol() is not IField field || field.MetadataToken != Field)
                    declaration.Remove();
            }
        }
    }

    /// <summary>
    /// Decompile a member to a syntax tree in which every call writes its arguments in
    /// parameter order, with no named arguments, and a call to an extension method is a static
    /// call whose first argument is the receiver. Thread-safe.
    /// </summary>
    /// <remarks>
    /// A call site search maps each argument to its parameter by position. The host's own
    /// decompiler renders calls for reading: it may name and reorder arguments, and it writes
    /// extension calls. This second decompiler turns named arguments off and has a type system of
    /// its own, built with <c>ExtensionMethods</c> off over the files the host's own found
    /// (<see cref="LoadedReferences"/>): ILSpy writes a call as an extension call where the type
    /// system marks the method as an extension method, and the type system reads the setting only
    /// when it is built. The setting itself keeps a foreach from hiding a call to an extension
    /// <c>GetEnumerator</c>. <c>OptionalArguments</c> stays on, so a trailing optional argument
    /// equal to its parameter's default is left out, as in the code the host's own decompiler
    /// writes, and <see cref="CallSiteFinder"/> gives a parameter left out its default.
    /// <c>ParamsCollections</c> is off as well, so that the type system reads params on an array
    /// alone and the search takes the collection the compiler builds for a params collection as
    /// one argument: with it on, the call to an indexer over a params span is reported as not shown.
    /// The case: CallSites_OfAParameterThatTakesAnyNumberOfArguments_ListsEveryCall in
    /// ParamsCollectionTests. <c>InlineArrays</c> is off too, so that an inline array's element and
    /// span stay the calls to the compiler's helpers that the IL makes: with it on, the search
    /// counts such a call in the IL and not in the C#, and reports its caller as not shown. The
    /// case: CallSites_OfTheCompilersInlineArrayHelper_ListsEveryCall in LanguageVersionTests.
    /// C# 14's extension members stay on, since a call to one is written as a static call all the
    /// same.
    /// Library behavior, read in ICSharpCode.Decompiler 11.3.0.10298: the call builder writes an
    /// extension call where the method is an extension method in the type system it reads
    /// (<c>CallBuilder.TryUseExtensionMethodSyntax</c>). The case:
    /// FindCallSites_OnAnExtensionMethod_WritesEachCallInItsStaticForm in CallSiteTests.
    /// Library behavior, read in ICSharpCode.Decompiler 11.3.0.10298: with <c>ExtensionMethods</c>
    /// off, a call to a C# 14 extension member, static or instance, is written as a static call.
    /// The case: the callers of get_ForwardingFunction(Option) of
    /// Microsoft.DotNet.Cli.CommandLine.ForwardedOptionExtensions in the .NET 10 SDK.
    /// </remarks>
    public ICSharpCode.Decompiler.CSharp.Syntax.SyntaxTree DecompileWithPositionalArguments(
        IEntity entity)
    {
        lock (_decompilerLock)
            return PositionalDecompiler().Decompile(entity.MetadataToken);
    }

    /// <summary>
    /// The decompiler <see cref="DecompileWithPositionalArguments"/> writes with, built on first
    /// use. Called under <c>_decompilerLock</c>.
    /// </summary>
    private CSharpDecompiler PositionalDecompiler()
    {
        if (_positionalDecompiler is null)
        {
            var settings = CreateSettings();
            settings.NamedArguments = false;
            settings.NonTrailingNamedArguments = false;
            settings.ExtensionMethods = false;
            settings.ParamsCollections = false;
            settings.InlineArrays = false;
            var typeSystem = new DecompilerTypeSystem(_peFile, new LoadedReferences(_decompiler.TypeSystem), settings);
            _positionalDecompiler = DecompilerSteps.AddTo(new CSharpDecompiler(typeSystem, settings));
        }
        return _positionalDecompiler;
    }

    /// <summary>
    /// For the methods of other assemblies that <paramref name="rows"/>, member reference rows
    /// of this assembly, name, the key each row stands under, as the syntax trees of
    /// <see cref="DecompileWithPositionalArguments"/> name them: a method of such a tree that one
    /// of the rows resolves to in that tree's type system gives the row's key, and any other
    /// method a nil handle. Thread-safe.
    /// </summary>
    /// <remarks>
    /// A tree names such a method through the type system that resolved the row of its call, so
    /// the rows are resolved in that one, and a method is known by its declaration's type, name,
    /// type parameter count, parameter and return types rather than by its object, which a
    /// call resolves in the generic context of the method that makes it.
    /// Library behavior, read in ICSharpCode.Decompiler 11.3.0.10298: the rows of one method on
    /// two constructions of its generic type give one key, whether or not the library was found.
    /// The case: Gadget&lt;&gt;.Add in CallSites_OnAMethodOfAnotherAssembly_ListsEachCallWithItsArguments
    /// in ExternalCallSiteTests.
    /// </remarks>
    public Func<IMethod, EntityHandle> KeysOfCalled(IReadOnlyDictionary<EntityHandle, EntityHandle> rows)
    {
        var keys = new Dictionary<string, EntityHandle>(StringComparer.Ordinal);
        lock (_decompilerLock)
        {
            var module = (MetadataModule)PositionalDecompiler().TypeSystem.MainModule;
            foreach (var (row, key) in rows)
            {
                if (Decoding.OrNull(module, row, () => module.ResolveMethod(row, default)) is { } method)
                    keys.TryAdd(CalledKey(method), key);
            }
        }
        return method => keys.GetValueOrDefault(CalledKey(method));
    }

    /// <summary>What <see cref="KeysOfCalled"/> knows a method of another assembly by.</summary>
    private static string CalledKey(IMethod method)
    {
        var declaration = (IMethod)method.MemberDefinition;
        var type = declaration.DeclaringType is ParameterizedType constructed ? constructed.GenericType : declaration.DeclaringType;
        return $"{type.ReflectionName}::{declaration.Name}`{declaration.TypeParameters.Count}(" +
            string.Join(",", declaration.Parameters.Select(parameter => parameter.Type.ReflectionName)) +
            $"){declaration.ReturnType.ReflectionName}";
    }

    /// <summary>
    /// Decompile <paramref name="types"/>, top-level types of this assembly, for a search over
    /// their text, and hand each to <paramref name="texts"/> as <see cref="CodeTextPass"/> packs
    /// it. Thread-safe, and not serialized against the host's own decompiler.
    /// </summary>
    /// <remarks>
    /// The pass runs on a type system built for it and dropped with it. A type system keeps what
    /// it is asked for, so a pass over a large assembly leaves about 190 MB in it (measured on a
    /// game assembly of 16 MB), which on the host's own would put the process over the memory
    /// budget and have the registry close this host with everything it holds. The pass reads the
    /// assembly through the image the host has loaded, and its references through the files the
    /// host's decompiler holds (<see cref="LoadedReferences"/>), so that it decompiles against the
    /// very libraries the host's other answers come from, which its kept text is known by
    /// (<see cref="ReferenceStamps"/>), and opens and reads nothing. It writes with the host's
    /// settings, so that a line it finds is a line of decompile's answer, in a C# 14 extension
    /// block as well, whose members own their lines through the methods the compiler made of them
    /// (<see cref="CodeTextPass"/>). Those files are read by the host's decompiler under the
    /// host's lock meanwhile, which a pass does not take: a library held in memory is read without
    /// a lock, and one opened from outside every allowed root is read in blocks that
    /// System.Reflection.Metadata's StreamMemoryBlockProvider maps or reads under a lock of its
    /// own, read in System.Reflection.Metadata 10.0.
    /// </remarks>
    public void DecompileForSearch(
        IReadOnlyList<TypeDefinitionHandle> types, CodeTextStore.Search texts, CodeTextPass.Limit limit)
    {
        var settings = CreateSettings();
        var typeSystem = new DecompilerTypeSystem(_peFile, new LoadedReferences(_decompiler.TypeSystem), settings);
        CodeTextPass.Run(typeSystem, settings, types, texts, limit);
    }

    /// <summary>
    /// Every method body in the assembly that calls one of <paramref name="targets"/>, with the
    /// number of <c>call</c>, <c>callvirt</c> and <c>newobj</c> instructions that call each
    /// target, one entry per body and target. A body here is a method as the compiler emitted
    /// it, so a lambda or an iterator's state machine counts separately from the method it was
    /// written in. Thread-safe.
    /// </summary>
    /// <remarks>
    /// A call is matched to its target statically, by the method the instruction names: a call
    /// made through a base or interface method is a call to that method, not to an override.
    /// A virtual call that names an override of one of <paramref name="slots"/>, each of them
    /// a target that introduced its slot, is counted as a call to that declaration, since it
    /// runs through the same slot as a call that names the declaration (see
    /// <see cref="BodiesNaming"/>). A method-group reference (<c>ldftn</c>) is not a call and
    /// is not counted. A call of a method that only passes a call on counts as the call that
    /// method makes (see <see cref="Proxies"/>).
    /// </remarks>
    public IReadOnlyList<(IMethod Method, IMethod Target, int Calls)> CountCallsTo(
        IReadOnlyCollection<IMethod> targets, IReadOnlyCollection<IMethod> slots)
    {
        lock (_decompilerLock)
        {
            var module = (MetadataModule)TypeSystem.MainModule;
            return BodiesNaming(targets, opCode => opCode is ILOpCode.Call or ILOpCode.Callvirt or ILOpCode.Newobj, slots)
                .Select(found => (module.GetDefinition(found.Body), found.Target, found.Count))
                .ToList();
        }
    }

    /// <summary>
    /// <see cref="CountCallsTo"/> for methods of other assemblies, each of
    /// <paramref name="targets"/> known by its key and named by the member reference rows that
    /// <paramref name="rows"/> maps to that key: an instruction that names one of the rows, also
    /// as an instance of a generic method, counts as a call to its key's target. A call through a
    /// slot is counted under the declaration it names, since the slot's other declarations are
    /// in another assembly. Thread-safe.
    /// </summary>
    public IReadOnlyList<(IMethod Method, IMethod Target, int Calls)> CountCallsThrough(
        IReadOnlyDictionary<EntityHandle, IMethod> targets, IReadOnlyDictionary<EntityHandle, EntityHandle> rows)
    {
        lock (_decompilerLock)
        {
            var module = (MetadataModule)TypeSystem.MainModule;
            return BodiesNaming(targets, opCode => opCode is ILOpCode.Call or ILOpCode.Callvirt or ILOpCode.Newobj, [], rows)
                .Select(found => (module.GetDefinition(found.Body), found.Target, found.Count))
                .ToList();
        }
    }

    /// <summary>
    /// Every method whose code names <paramref name="method"/>, a method this assembly defines,
    /// in an instruction <see cref="NamesAMethod"/> accepts. A method here is one as the
    /// compiler emitted it, so a use inside a lambda is the lambda's, which
    /// <see cref="AttributeToSource"/> reports under the method it was written in. Thread-safe.
    /// </summary>
    /// <remarks>
    /// An instruction that names the method itself counts. A call through a declaration the
    /// method overrides names that declaration, and a call of a base class's member the method
    /// hides names that member, whichever of them runs. For a method that introduced a virtual
    /// slot, a virtual call or a virtual method-group reference that names an override of it
    /// counts as well: it runs through the slot as one that names the method does, and which
    /// of the two an instruction names is the compiler's choice (see
    /// <see cref="BodiesNaming"/>). For an override, only what names that override counts.
    /// ILSpyX's "Used By" analyzers for a method are not asked: the one for a method that is
    /// not virtual also counts a virtual call of the nearest base class member with the
    /// method's name and parameters, which lists the users of a hidden member under the member
    /// that hides it, and both end in an error on a body that breaks off inside an instruction
    /// naming a method. Code that calls a method which only passes a call on to
    /// <paramref name="method"/> names it as well (see <see cref="Proxies"/>).
    /// </remarks>
    public IReadOnlyList<ISymbol> FindMethodUsers(IMethod method)
    {
        lock (_decompilerLock)
        {
            var module = (MetadataModule)TypeSystem.MainModule;
            var asked = (IMethod)method.MemberDefinition;
            IMethod[] slots = SymbolResolver.IntroducesSlot(asked) ? [asked] : [];
            return BodiesNaming([asked], NamesAMethod, slots)
                .Select(found => (ISymbol)module.GetDefinition(found.Body))
                .ToList();
        }
    }

    /// <summary>
    /// True for an instruction whose operand names a method: a call, the creation of an object,
    /// a jump, and the loading of a method's address or of its token.
    /// </summary>
    public static bool NamesAMethod(ILOpCode opCode) => opCode is ILOpCode.Call or ILOpCode.Callvirt
        or ILOpCode.Newobj or ILOpCode.Jmp or ILOpCode.Ldftn or ILOpCode.Ldvirtftn or ILOpCode.Ldtoken;

    /// <summary>
    /// Each of <paramref name="targets"/> a method body names in an instruction
    /// <paramref name="isUse"/> accepts, with the number of those instructions, for every method
    /// body in the assembly: one entry per body and target. Called under <c>_decompilerLock</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// An instruction is matched to the method it names, by that method's own row, also where it
    /// names the method through a reference row, as code does for a method of a generic type,
    /// or as an instance of a generic method. What a proxy names is counted for the bodies that
    /// call the proxy, once for each of their calls, since that is where the decompiled code
    /// shows it (see <see cref="Proxies"/>).
    /// </para>
    /// <para>
    /// A virtual instruction, <c>callvirt</c> or <c>ldvirtftn</c>, that names an override is
    /// booked under the declaration that introduced the override's slot, when that declaration
    /// is one of <paramref name="slots"/>, each of which is a target. Such an instruction runs
    /// through the slot whichever declaration of it the compiler wrote. A C# compiler names
    /// the slot's declaration, except for a method with a type parameter of its own, where it
    /// names the nearest override the receiver's class sees, and for an override with a more
    /// specific return type, which a call on an object of its class names; the VB compiler
    /// names the nearest override for any method, and the F# compiler in some calls. A call
    /// that is not virtual, as through <c>base.</c> or Visual Basic's <c>MyClass</c>, runs
    /// exactly the method it names and is booked under it.
    /// </para>
    /// </remarks>
    private List<(MethodDefinitionHandle Body, IMethod Target, int Count)> BodiesNaming(
        IReadOnlyCollection<IMethod> targets, Func<ILOpCode, bool> isUse, IReadOnlyCollection<IMethod> slots) =>
        BodiesNaming(targets.ToDictionary(t => t.MetadataToken), isUse, slots);

    /// <summary>
    /// <see cref="BodiesNaming(IReadOnlyCollection{IMethod}, Func{ILOpCode, bool}, IReadOnlyCollection{IMethod})"/>
    /// for targets known by a key each, <paramref name="targetsByToken"/>: a method's own token
    /// for a method of this assembly, and for a method of another one the key that
    /// <paramref name="rows"/> maps each member reference row naming it to.
    /// </summary>
    private List<(MethodDefinitionHandle Body, IMethod Target, int Count)> BodiesNaming(
        IReadOnlyDictionary<EntityHandle, IMethod> targetsByToken, Func<ILOpCode, bool> isUse,
        IReadOnlyCollection<IMethod> slots, IReadOnlyDictionary<EntityHandle, EntityHandle> rows = null)
    {
        var targets = targetsByToken.Values;
        var targetNames = targets.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        var slotTokens = slots.Select(slot => slot.MetadataToken).ToHashSet();
        var slotNames = slots.Select(slot => slot.Name).ToHashSet(StringComparer.Ordinal);
        var slotOf = new Dictionary<EntityHandle, EntityHandle>();
        var module = (MetadataModule)TypeSystem.MainModule;
        var metadata = _peFile.Metadata;
        var named = new Dictionary<EntityHandle, EntityHandle>();
        var found = new List<(MethodDefinitionHandle Body, IMethod Target, int Count)>();
        var entries = new Dictionary<(MethodDefinitionHandle, EntityHandle), int>();
        var proxies = Proxies();

        foreach (var handle in metadata.MethodDefinitions)
        {
            var definition = metadata.GetMethodDefinition(handle);
            if (definition.RelativeVirtualAddress == 0)
                continue;

            Dictionary<EntityHandle, int> inBody = null;
            try
            {
                var reader = _peFile.GetMethodBody(definition.RelativeVirtualAddress).GetILReader();
                while (reader.RemainingBytes > 0)
                {
                    var opCode = reader.DecodeOpCode();
                    if (isUse(opCode))
                    {
                        var virtualUse = opCode is ILOpCode.Callvirt or ILOpCode.Ldvirtftn;
                        var target = TargetOf(MetadataTokenHelpers.EntityHandleOrNil(reader.ReadInt32()), virtualUse);
                        if (!target.IsNil)
                        {
                            inBody ??= [];
                            inBody[target] = inBody.GetValueOrDefault(target) + 1;
                        }
                    }
                    else
                    {
                        reader.SkipOperand(opCode);
                    }
                }
            }
            catch (BadImageFormatException)
            {
                // The body breaks off, or the metadata reader cannot decode it further. What it
                // names up to there counts; the rest cannot be read either way.
            }

            if (inBody is null)
                continue;
            foreach (var (target, count) in inBody)
            {
                if (!proxies.TryGetValue(handle, out var proxy))
                {
                    Book(handle, target, count);
                    continue;
                }
                if (proxy.AddressTaken)
                    Book(handle, target, count);
                foreach (var (caller, calls) in proxy.Callers)
                    Book(caller, target, count * calls);
            }
        }
        return found;

        // A body can name a target itself and through a proxy; it keeps one entry.
        void Book(MethodDefinitionHandle body, EntityHandle target, int count)
        {
            if (entries.TryGetValue((body, target), out var index))
                found[index] = (body, found[index].Target, found[index].Count + count);
            else
            {
                entries[(body, target)] = found.Count;
                found.Add((body, targetsByToken[target], count));
            }
        }

        // The token of the target the operand's instruction is booked under, or a nil handle for
        // anything else: another method, or a row that cannot be decoded, after which the body is
        // read on. virtualUse says that the instruction is a virtual one.
        EntityHandle TargetOf(EntityHandle operand, bool virtualUse)
        {
            try
            {
                switch (operand.Kind)
                {
                    case HandleKind.MethodDefinition:
                        return Booked(operand, virtualUse);
                    case HandleKind.MethodSpecification:
                        return TargetOf(metadata.GetMethodSpecification((MethodSpecificationHandle)operand).Method, virtualUse);
                    case HandleKind.MemberReference when rows is not null:
                        return rows.GetValueOrDefault(operand);
                    case HandleKind.MemberReference:
                        if (!named.TryGetValue(operand, out var definition))
                            named[operand] = definition = DefinitionNamed(operand);
                        return definition.IsNil ? default : Booked(definition, virtualUse);
                    default:
                        return default;
                }
            }
            catch (BadImageFormatException)
            {
                return default;
            }
        }

        // What an instruction naming a method of this assembly is booked under: for a virtual
        // one that names an override of a slot, that slot's declaration, and otherwise the
        // method itself when it is a target.
        EntityHandle Booked(EntityHandle definition, bool virtualUse)
        {
            if (virtualUse && slotTokens.Count > 0 && SlotOf(definition) is { IsNil: false } slot)
                return slot;
            return targetsByToken.ContainsKey(definition) ? definition : default;
        }

        // The one of slots that the method overrides, or a nil handle. An override is virtual
        // by its flags and has the name of the declaration it overrides, which are cheap
        // filters; only a method that passes both is looked up. Whether it is a new slot does
        // not filter: an override with a more specific return type is one. A method of a class
        // whose base types cannot all be read (TypeWalker.PassedOver) is no override known, since
        // no walk over them can be made.
        EntityHandle SlotOf(EntityHandle definition)
        {
            if (slotOf.TryGetValue(definition, out var slot))
                return slot;
            var handle = (MethodDefinitionHandle)definition;
            var row = metadata.GetMethodDefinition(handle);
            const System.Reflection.MethodAttributes dispatch = System.Reflection.MethodAttributes.Static
                | System.Reflection.MethodAttributes.Virtual;
            slot = (row.Attributes & dispatch) == System.Reflection.MethodAttributes.Virtual
                && slotNames.Contains(metadata.GetString(row.Name))
                && module.GetDefinition(handle) is { } method
                && !TypeWalker.PassedOver(method.DeclaringTypeDefinition, out _)
                && Overriding.Of(method)
                && SymbolResolver.SlotDeclarationOf(method) is { } declaration
                && declaration.ParentModule == module
                && slotTokens.Contains(declaration.MetadataToken)
                ? declaration.MetadataToken
                : default;
            return slotOf[definition] = slot;
        }

        // The method of this assembly a reference row names, as code names a method of a
        // generic type, or a nil handle. The name is a cheap filter, since a slot is a target
        // and an override has its name; only a row that passes it is resolved, and one that
        // cannot be decoded names nothing (Decoding).
        EntityHandle DefinitionNamed(EntityHandle reference)
        {
            var name = metadata.GetString(metadata.GetMemberReference((MemberReferenceHandle)reference).Name);
            return targetNames.Contains(name)
                && Decoding.OrNull(module, reference, () => (module.ResolveEntity(reference, default) as IMember)?.MemberDefinition)
                    is { } resolved
                && resolved.ParentModule == module
                && resolved.MetadataToken.Kind == HandleKind.MethodDefinition
                ? resolved.MetadataToken
                : default;
        }
    }

    /// <summary>
    /// The members whose code calls a method <paramref name="isTarget"/> accepts, each with one
    /// entry per call. A method is matched by the full name of the type declaring it, with '+'
    /// for nesting, and by its name, as the call instruction names them, so the assembly that
    /// defines it need not load. A method-group reference counts as a call. A call in code the
    /// compiler generated, such as a lambda or an iterator's state machine, counts toward the
    /// member the decompiler shows it in, whose <see cref="MethodUnit"/> holds it; generated code
    /// no member's unit holds counts as a member of its own. Thread-safe.
    /// </summary>
    public IReadOnlyList<(IMethod Member, IReadOnlyList<(string Type, string Name)> Calls)> MembersCalling(
        Func<string, string, bool> isTarget) =>
        MembersUsing(opCode => opCode is ILOpCode.Call or ILOpCode.Callvirt or ILOpCode.Newobj
            or ILOpCode.Ldftn or ILOpCode.Ldvirtftn, isTarget);

    /// <summary>
    /// The members whose code stores to a field <paramref name="isTarget"/> accepts, each with one
    /// entry per store, matched and attributed as <see cref="MembersCalling"/> matches and
    /// attributes a call. Thread-safe.
    /// </summary>
    public IReadOnlyList<(IMethod Member, IReadOnlyList<(string Type, string Name)> Stores)> MembersStoring(
        Func<string, string, bool> isTarget) =>
        MembersUsing(opCode => opCode is ILOpCode.Stfld or ILOpCode.Stsfld, isTarget);

    /// <summary>
    /// The members whose code loads a field <paramref name="isTarget"/> accepts, its value or its
    /// address, each with one entry per load, matched and attributed as <see cref="MembersCalling"/>
    /// matches and attributes a call. Thread-safe.
    /// </summary>
    public IReadOnlyList<(IMethod Member, IReadOnlyList<(string Type, string Name)> Loads)> MembersLoading(
        Func<string, string, bool> isTarget) =>
        MembersUsing(opCode => opCode is ILOpCode.Ldfld or ILOpCode.Ldflda or ILOpCode.Ldsfld or ILOpCode.Ldsflda, isTarget);

    /// <summary>
    /// The members whose code holds an instruction <paramref name="isUse"/> accepts whose operand
    /// names a method or field <paramref name="isTarget"/> accepts, by the full name of its declaring
    /// type and its name.
    /// </summary>
    private IReadOnlyList<(IMethod Member, IReadOnlyList<(string Type, string Name)> Uses)> MembersUsing(
        Func<ILOpCode, bool> isUse, Func<string, string, bool> isTarget)
    {
        lock (_decompilerLock)
        {
            var module = (MetadataModule)TypeSystem.MainModule;
            var metadata = _peFile.Metadata;
            var members = new Dictionary<EntityHandle, (IMethod Member, List<(string Type, string Name)> Uses)>();
            var units = new Dictionary<EntityHandle, HashSet<EntityHandle>>();

            foreach (var handle in metadata.MethodDefinitions)
            {
                var definition = metadata.GetMethodDefinition(handle);
                if (definition.RelativeVirtualAddress == 0)
                    continue;

                List<(string Type, string Name)> uses = null;
                try
                {
                    var reader = _peFile.GetMethodBody(definition.RelativeVirtualAddress).GetILReader();
                    while (reader.RemainingBytes > 0)
                    {
                        var opCode = reader.DecodeOpCode();
                        if (isUse(opCode))
                        {
                            var token = MetadataTokenHelpers.EntityHandleOrNil(reader.ReadInt32());
                            (string Type, string Name)? operand;
                            try
                            {
                                operand = OperandName(token);
                            }
                            catch (Exception e) when (Decoding.Failed(e))
                            {
                                // A row the file lacks, or one that cannot be read, names nothing
                                // that can run, and the pass reads on past it, as the other passes
                                // over the bodies do.
                                operand = null;
                            }
                            if (operand is { } named && isTarget(named.Type, named.Name))
                                (uses ??= []).Add(named);
                        }
                        else
                        {
                            reader.SkipOperand(opCode);
                        }
                    }
                }
                catch (BadImageFormatException)
                {
                    // The body breaks off, or the metadata reader cannot decode it further. What it
                    // names up to there counts, as in the other passes over the method bodies, and
                    // where the code breaks off inside an instruction, the answer names the method
                    // (BrokenBodies).
                }

                if (uses is null)
                    continue;
                var member = MemberShowing(module.GetDefinition(handle), units);
                if (!members.TryGetValue(member.MetadataToken, out var entry))
                    members[member.MetadataToken] = entry = (member, []);
                entry.Uses.AddRange(uses);
            }
            return members.Values
                .Select(entry => (entry.Member, (IReadOnlyList<(string Type, string Name)>)entry.Uses))
                .ToList();

            // The declaring type's full name and the name of the method or field an instruction
            // names, or null for a member of a generic type's instance, which is never matched.
            (string Type, string Name)? OperandName(EntityHandle operand)
            {
                switch (operand.Kind)
                {
                    case HandleKind.MethodSpecification:
                        return OperandName(metadata.GetMethodSpecification((MethodSpecificationHandle)operand).Method);
                    case HandleKind.MemberReference:
                        var reference = metadata.GetMemberReference((MemberReferenceHandle)operand);
                        return reference.Parent.Kind is HandleKind.TypeReference or HandleKind.TypeDefinition
                            ? (reference.Parent.GetFullTypeName(metadata).ReflectionName, metadata.GetString(reference.Name))
                            : null;
                    case HandleKind.MethodDefinition:
                        var method = metadata.GetMethodDefinition((MethodDefinitionHandle)operand);
                        return (((EntityHandle)method.GetDeclaringType()).GetFullTypeName(metadata).ReflectionName,
                            metadata.GetString(method.Name));
                    case HandleKind.FieldDefinition:
                        var field = metadata.GetFieldDefinition((FieldDefinitionHandle)operand);
                        return (((EntityHandle)field.GetDeclaringType()).GetFullTypeName(metadata).ReflectionName,
                            metadata.GetString(field.Name));
                    default:
                        return null;
                }
            }
        }
    }

    /// <summary>
    /// The member whose decompiled code shows <paramref name="method"/>'s body: the method itself,
    /// or for code the compiler generated, the method or accessor of the type it was generated for
    /// whose <see cref="MethodUnit"/> holds it. Code F# generated apart from its function, which
    /// the decompiler writes as a member of its own (<see cref="CompilerGeneratedFilter.IsShownApart"/>),
    /// is that member. Units are computed once into <paramref name="units"/>. Called under
    /// <c>_decompilerLock</c>.
    /// </summary>
    private IMethod MemberShowing(IMethod method, Dictionary<EntityHandle, HashSet<EntityHandle>> units)
    {
        if (!CompilerGeneratedFilter.IsCompilerGenerated(method) || CompilerGeneratedFilter.IsShownApart(method)
            || method.DeclaringTypeDefinition is not { } declaring)
            return method;

        foreach (var candidate in WrittenMembers(OwnerOf(declaring)))
        {
            if (!units.TryGetValue(candidate.MetadataToken, out var unit))
                units[candidate.MetadataToken] = unit = MethodUnit(candidate).Select(part => part.MetadataToken).ToHashSet();
            if (unit.Contains(method.MetadataToken))
                return candidate;
        }
        return method;
    }

    /// <summary>
    /// The methods and accessors of <paramref name="type"/> that someone wrote, each of which
    /// generated code can belong to.
    /// </summary>
    private static IEnumerable<IMethod> WrittenMembers(ITypeDefinition type) =>
        type.DeclaredMethods().Where(candidate => !CompilerGeneratedFilter.IsCompilerGenerated(candidate))
            .Concat(type.Properties.SelectMany(property => new[] { property.Getter, property.Setter }))
            .Concat(type.Events.SelectMany(@event => new[] { @event.AddAccessor, @event.RemoveAccessor, @event.InvokeAccessor }))
            .Where(candidate => candidate is not null);

    /// <summary>
    /// Build an AnalyzerContext for the ILSpyX analyzer infrastructure.
    /// Private — callers go through <see cref="RunAnalyzer"/>, which serializes
    /// the analyzer call against the decompiler via <c>_decompilerLock</c>.
    /// </summary>
    private AnalyzerContext CreateAnalyzerContext(CancellationToken ct = default)
    {
        return new AnalyzerContext
        {
            AssemblyList = _assemblyList,
            Language = new StubLanguage(),
            CancellationToken = ct,
            SortResults = true
        };
    }

    /// <summary>
    /// Run an ILSpyX analyzer by header name (e.g., "Instantiated By", "Exposed By").
    /// Returns the analyzer results as a list of symbols. Thread-safe — analyzers
    /// walk the underlying assembly metadata, so the call serializes against
    /// the decompiler through <c>_decompilerLock</c>.
    /// </summary>
    /// <param name="analyzerName">
    /// The type name of the analyzer to run, which then runs whether or not it would show the
    /// symbol; <c>null</c> runs the first analyzer under the header that shows it.
    /// </param>
    /// <remarks>
    /// <para>
    /// The analyzers look for the assembly's references through a search of their own, which
    /// ILens does not reach: it reads the dependency manifest beside the assembly and looks up
    /// each name the assembly gives a reference or a module, before anything checks the path it
    /// makes, and Windows connects to a computer whose share such a path names. An analyzer is
    /// therefore not run on an assembly that names a reference or module by anything but a file
    /// name, or whose manifest leads out of the NuGet package folders, is a link or cannot be read
    /// (<see cref="DependencyManifest.LeadsOut"/>); the question is an error that says why.
    /// </para>
    /// <para>
    /// Library behavior, read in ICSharpCode.ILSpyX 11.3.0.10298: AnalyzerScope.ConstructTypeSystem
    /// builds a type system over LoadedAssembly.GetAssemblyResolver with loadOnDemand false, whose
    /// MyAssemblyResolver asks GetUniversalResolver, a UniversalAssemblyResolver built with the
    /// assembly's file name, for every reference (FindAssemblyFile) and asks File.Exists of every
    /// module it combines with the assembly's folder (ResolveModuleAsync), except a module name
    /// that holds '/', '\' or ':'; it opens no file that is not loaded already. The type system
    /// asks it for the references of the references too (ReferenceClosure, see NotLoaded). The
    /// case: ReferenceBoundsTests.
    /// </para>
    /// </remarks>
    public IReadOnlyList<ISymbol> RunAnalyzer(string header, ISymbol symbol, string analyzerName = null,
        CancellationToken ct = default)
    {
        if (_analyzersRefused is { } reason)
            throw new InvalidOperationException(
                $"This analysis is not run on {Path.GetFileName(AssemblyPath)}: the reference search it runs on " +
                $"follows what the assembly names, and {reason}.");
        lock (_decompilerLock)
        {
            // Multiple analyzers can share the same header (e.g., "Used By" exists
            // for types, methods, and fields). Find the one that accepts this symbol.
            foreach (var (attr, analyzerType) in ExportAnalyzerAttribute.GetAnnotatedAnalyzers()
                .Where(a => a.AttributeData.Header == header
                    && (analyzerName is null || a.AnalyzerType.Name == analyzerName)))
            {
                var analyzer = (IAnalyzer)Activator.CreateInstance(analyzerType)!;
                if (analyzerName is not null || analyzer.Show(symbol))
                {
                    var context = CreateAnalyzerContext(ct);
                    return analyzer.Analyze(symbol, context).ToList();
                }
            }

            return Array.Empty<ISymbol>();
        }
    }

    /// <summary>
    /// Report each result of a "who uses this?" question under the member it was written in:
    /// a use inside a lambda, local function, iterator or async body under the method that
    /// contains it, and a use inside an accessor under its property or event. Returns one
    /// result per input, in order. Thread-safe — reads method bodies, so the call serializes
    /// against the decompiler through <c>_decompilerLock</c>.
    /// </summary>
    /// <remarks>
    /// The incoming analyzers get an empty map from <see cref="StubLanguage.GetCodeMappingInfo"/>
    /// and report a use inside generated code under the generated method, as ILens's own passes
    /// over the method bodies do. This is the one place that attributes it to source, so every
    /// incoming kind gives the same answer whatever produced it. A source method reported twice this way, once directly
    /// and once through its generated code, is one line in analyze's answer, which prints
    /// once what prints alike in the full form as well. Fields and types the compiler
    /// generated pass through unchanged. With <paramref name="shownApartAsIs"/>, code F#
    /// generated apart from its function, which the decompiler writes as a member of its own
    /// (<see cref="CompilerGeneratedFilter.IsShownApart"/>), passes through unchanged too, as the
    /// answers that show code name it: call_sites finds a call in the decompiled code of the
    /// member it names, which for such code is that member.
    /// </remarks>
    public IReadOnlyList<ISymbol> AttributeToSource(IReadOnlyList<ISymbol> results, bool shownApartAsIs = false)
    {
        lock (_decompilerLock)
        {
            var writtenIn = new Dictionary<EntityHandle, Dictionary<EntityHandle, EntityHandle>>();
            return results
                .Select(result => result is IMethod method && !(shownApartAsIs && CompilerGeneratedFilter.IsShownApart(method))
                    ? SourceMemberOf(method, writtenIn)
                    : result)
                .ToList();
        }
    }

    private ISymbol SourceMemberOf(IMethod method, Dictionary<EntityHandle, Dictionary<EntityHandle, EntityHandle>> writtenIn)
    {
        var source = SourceMethodOf(method, writtenIn);
        return (ISymbol)source.AccessorOwner ?? source;
    }

    /// <summary>
    /// The method <paramref name="method"/> was written in: the method or accessor of the type
    /// it was generated in whose <see cref="MethodParts"/> hold it. <paramref name="method"/>
    /// itself when the compiler did not generate it, and when no member's parts hold it, as for
    /// an iterator class's <c>Reset</c>. The parts of each type's members are collected once
    /// into <paramref name="writtenIn"/>. Called under <c>_decompilerLock</c>.
    /// </summary>
    /// <remarks>
    /// An ILSpyX analyzer hands out methods of a type system of its own over the same file.
    /// The parts are read in this host's type system, and the answer comes from the one
    /// <paramref name="method"/> came from.
    /// </remarks>
    private IMethod SourceMethodOf(IMethod method, Dictionary<EntityHandle, Dictionary<EntityHandle, EntityHandle>> writtenIn)
    {
        var main = (MetadataModule)TypeSystem.MainModule;
        if (method.ParentModule is not MetadataModule module || module.MetadataFile != main.MetadataFile
            || method.MetadataToken.IsNil || method.MetadataToken.Kind != HandleKind.MethodDefinition
            || !CompilerGeneratedFilter.IsCompilerGenerated(method)
            || main.GetDefinition((MethodDefinitionHandle)method.MetadataToken) is not { DeclaringTypeDefinition: not null } definition)
            return method;

        var owner = OwnerOfCode(definition);
        if (!writtenIn.TryGetValue(owner.MetadataToken, out var sources))
        {
            writtenIn[owner.MetadataToken] = sources = [];
            // A generated method of the type that no written member reaches may hold generated
            // code of its own, as the method made of a file's top-level statements does with
            // its lambdas. It is asked after the written members, which come first for a part
            // two candidates reach.
            var generated = owner.DeclaredMethods().Where(CompilerGeneratedFilter.IsCompilerGenerated);
            foreach (var candidate in WrittenMembers(owner).Concat(generated))
            {
                // A generated method that is a part already was read together with its member.
                if (sources.ContainsKey(candidate.MetadataToken))
                    continue;
                foreach (var part in MethodParts(candidate).Skip(1))
                    sources.TryAdd(part.MetadataToken, candidate.MetadataToken);
            }
        }
        return sources.TryGetValue(method.MetadataToken, out var source)
            ? module.GetDefinition((MethodDefinitionHandle)source)
            : method;
    }

    /// <summary>
    /// The methods of the assembly whose code the IL reader cannot read to its end
    /// (<see cref="ILens.BrokenBodies.In"/>), read at the first call and kept. Thread-safe.
    /// </summary>
    public IReadOnlySet<MethodDefinitionHandle> BodiesBreakingOff()
    {
        lock (_decompilerLock)
            return _bodiesBreakingOff ??= ILens.BrokenBodies.In(_peFile);
    }

    /// <summary>
    /// The line that ends an answer which read the code of <paramref name="scope"/>, or of every
    /// method of the assembly where it is null (<see cref="ILens.BrokenBodies.Line"/>), or null
    /// where none of them breaks off. A method is named as the answers name the members they
    /// list: generated code under the member it was written in, and an accessor as its property
    /// or event (<see cref="AttributeToSource"/>); with <paramref name="shownApartAsIs"/>, as the
    /// answers that show code name it, code F# generated apart from its function as the member
    /// that holds it. Thread-safe.
    /// </summary>
    public string NotCheckedBrokenBodies(IEnumerable<MethodDefinitionHandle> scope = null, bool shownApartAsIs = false)
    {
        var broken = BodiesBreakingOff();
        if (broken.Count == 0)
            return null;
        var found = (scope is null ? broken : scope.Where(broken.Contains)).Distinct().ToList();
        return found.Count == 0 ? null : NamedLine(found, shownApartAsIs, (names, methodsOnly) => ILens.BrokenBodies.Line(names, methodsOnly));
    }

    /// <summary>
    /// The line that ends an answer which shows the code of <paramref name="scope"/>, methods of
    /// this assembly, where some of it, or a method's own signature, names an array of a rank the
    /// runtime refuses (<see cref="Decoding.MethodsNamingRefusedRanks"/>), or null where none
    /// does. The decompiler writes such an array with the nearest rank the runtime takes, and
    /// with no comment where the code only calls the array's constructor, so the code alone does
    /// not show it. Methods are named as <see cref="NotCheckedBrokenBodies"/> names them with
    /// shownApartAsIs. Thread-safe.
    /// </summary>
    public string NotCheckedRefusedRanks(IEnumerable<MethodDefinitionHandle> scope)
    {
        IReadOnlySet<MethodDefinitionHandle> refused;
        lock (_decompilerLock)
            refused = _refusedRanks ??= Decoding.MethodsNamingRefusedRanks(_peFile);
        if (refused.Count == 0)
            return null;
        var found = scope.Where(refused.Contains).Distinct().ToList();
        return found.Count == 0 ? null : NamedLine(found, shownApartAsIs: true, Decoding.Line);
    }

    /// <summary>
    /// <paramref name="line"/> for the methods <paramref name="found"/>, each named as the answers
    /// name the members they list (<see cref="AttributeToSource"/>), distinct and sorted.
    /// </summary>
    private string NamedLine(IReadOnlyList<MethodDefinitionHandle> found, bool shownApartAsIs,
        Func<IReadOnlyList<string>, bool, string> line)
    {
        var module = (MetadataModule)TypeSystem.MainModule;
        var members = AttributeToSource(found.Select(handle => (ISymbol)module.GetDefinition(handle)).ToList(), shownApartAsIs);
        var name = ReferenceFormatter.NamesFor(members);
        var named = members.GroupBy(name).OrderBy(member => member.Key, StringComparer.Ordinal).ToList();
        return line(named.Select(member => member.Key).ToList(),
            named.All(member => member.All(symbol => symbol is IMethod)));
    }

    /// <summary>
    /// Disassemble a method body to normalized IL text. The cross-assembly comparer
    /// builds a method's IL from it together with that of its generated code, for its
    /// verdict and for the IL-form output of <c>compare</c> (text equality = body
    /// equality across rebuilds, since operand tokens render as symbolic names).
    /// Returns <c>null</c> for a method with no body —
    /// abstract, extern, or an interface method, as <see cref="WhyNoBody"/> reads
    /// its row. Thread-safe — shares the
    /// per-host <c>_decompilerLock</c> with the C# decompiler so the underlying
    /// PE handle cannot be torn down mid-walk.
    ///
    /// Strips the disassembler's leading <c>// Method begins at RVA 0xNNNN</c>
    /// comment line — it's file-position metadata, not body content, and varies
    /// between rebuilds whenever anything earlier in the assembly shifts. Without
    /// this strip every method-body comparison across two real builds would
    /// false-positive on RVA-only differences.
    /// </summary>
    public string DisassembleMethodBody(IMethod method)
    {
        var token = method.MetadataToken;
        // Specialized generics and a few synthetic methods carry a non-
        // MethodDefinition handle (MemberReference, MethodSpecification). They
        // have no readable body in this assembly's metadata — return null and
        // let the caller treat that as "no body to compare".
        if (token.IsNil || token.Kind != HandleKind.MethodDefinition) return null;
        var handle = (MethodDefinitionHandle)token;
        var def = _peFile.Metadata.GetMethodDefinition(handle);
        if (def.RelativeVirtualAddress == 0) return null;

        lock (_decompilerLock)
        {
            var output = new PlainTextOutput(CodeWriter());
            var disasm = new MethodBodyDisassembler(output, CancellationToken.None)
            {
                DetectControlStructure = false
            };
            disasm.Disassemble(_peFile, handle);
            return StripRvaHeader(output.ToString());
        }
    }

    /// <summary>
    /// The IL header of <paramref name="method"/>, its <c>.method</c> line with its signature, which
    /// names each type it takes or returns with the library it comes from; null for a method this
    /// assembly does not define.
    /// </summary>
    /// <remarks>
    /// Library behavior, read in ICSharpCode.Decompiler 11.3.0.10298: ReflectionDisassembler's
    /// DisassembleMethodHeader writes a type of another assembly with that assembly's name in
    /// brackets before it, as the body's disassembly does. The case:
    /// CSharpVerdictTests.ABuildThatLacksALibraryItsCodeUses_KeepsBodies_AndTheAnswersNameTheLibrary,
    /// whose method names the other library only in its return type.
    /// </remarks>
    public string DisassembleMethodHeader(IMethod method)
    {
        var token = method.MetadataToken;
        if (token.IsNil || token.Kind != HandleKind.MethodDefinition) return null;
        lock (_decompilerLock)
        {
            var output = new PlainTextOutput(CodeWriter());
            new ReflectionDisassembler(output, CancellationToken.None)
                .DisassembleMethodHeader(_peFile, (MethodDefinitionHandle)token);
            return output.ToString();
        }
    }

    /// <summary>Why a method has no body in its file, as its row says.</summary>
    public enum MissingBody
    {
        /// <summary>The method has a body.</summary>
        None,
        /// <summary>Abstract, as an interface method without a default implementation is too.</summary>
        Abstract,
        /// <summary>Extern: a DllImport, or a call into the runtime's own code (InternalCall).</summary>
        Extern,
        /// <summary>The runtime provides its code, as it does a delegate's methods.</summary>
        Runtime,
        /// <summary>The row says nothing of why, as in a copy whose bodies a tool removed.</summary>
        Unstated,
    }

    /// <summary>
    /// Why <paramref name="method"/> has no body in this file, read from its row:
    /// <see cref="MissingBody.None"/> where the row holds the address of a body, which is where
    /// <see cref="DisassembleMethodBody"/> reads one.
    /// </summary>
    public MissingBody WhyNoBody(IMethod method)
    {
        var token = method.MetadataToken;
        if (token.IsNil || token.Kind != HandleKind.MethodDefinition) return MissingBody.Unstated;
        var row = _peFile.Metadata.GetMethodDefinition((MethodDefinitionHandle)token);
        if (row.RelativeVirtualAddress != 0) return MissingBody.None;
        if ((row.Attributes & System.Reflection.MethodAttributes.Abstract) != 0) return MissingBody.Abstract;
        if ((row.Attributes & System.Reflection.MethodAttributes.PinvokeImpl) != 0
            || (row.ImplAttributes & System.Reflection.MethodImplAttributes.InternalCall) != 0)
            return MissingBody.Extern;
        return (row.ImplAttributes & System.Reflection.MethodImplAttributes.CodeTypeMask)
            == System.Reflection.MethodImplAttributes.Runtime
                ? MissingBody.Runtime
                : MissingBody.Unstated;
    }

    /// <summary>
    /// Drop ILSpy's <c>// Method begins at RVA 0xNNNN</c> first line if present.
    /// The other comment lines the disassembler emits (<c>Header size</c>,
    /// <c>Code size</c>, <c>.maxstack</c>, locals block) are stable when the IL
    /// doesn't change, so they don't need stripping.
    /// </summary>
    private static string StripRvaHeader(string text)
    {
        const string rvaPrefix = "// Method begins at RVA ";
        if (!text.StartsWith(rvaPrefix, StringComparison.Ordinal)) return text;
        var newline = text.IndexOf('\n');
        return newline >= 0 ? text.Substring(newline + 1) : "";
    }

    /// <summary>
    /// The methods <c>compare</c> judges as one: <paramref name="method"/> first, then each method
    /// the compiler generated for it, in the order the IL first reaches them. These are its lambdas
    /// and local functions, the methods of its closure classes and of an iterator's or async
    /// method's state machine, and for a method Burst compiles, the copy of its code Burst keeps,
    /// <c>X$BurstManaged</c>. A generated method of another type the IL calls joins as well, such
    /// as an anonymous type's constructor, whose body names the properties the type's name leaves
    /// out. Thread-safe.
    /// </summary>
    /// <remarks>
    /// A generated class nested in the method's own type brings in all of its methods, because the
    /// runtime, not the method, calls a state machine's <c>MoveNext</c>. The class <c>&lt;&gt;c</c>
    /// is the exception: it holds the lambdas of every method of its type that capture nothing, so
    /// only the ones referenced join. Burst's wrapper class and delegate are walked through, which
    /// is how the copy is reached, but left out: Burst writes them from the method's signature, so
    /// they differ only where the signature does, or where Burst itself changed. A method of the
    /// wrapper asked about is its own first part.
    /// </remarks>
    public IReadOnlyList<IMethod> MethodUnit(IMethod method) => GeneratedFor(method, writtenOnly: false);

    /// <summary>
    /// The methods that hold the code someone wrote in <paramref name="method"/>, which
    /// <c>analyze</c> reports as one member: <paramref name="method"/> first, then its local
    /// functions and lambdas and theirs, of an iterator's or async method's class the
    /// methods that hold the method's body, and for a method Burst compiles, the copy of its code
    /// Burst keeps, <c>X$BurstManaged</c>. Thread-safe.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Narrower than <see cref="MethodUnit"/>, which counts everything the compiler generated
    /// for a method. A called method joins only when it is a local function, and a method
    /// whose address is taken only when the compiler generated it. A class nested in the type
    /// the code is read in joins only when it is an iterator's or async method's class, and
    /// then without its accessors and without the methods the compiler marks
    /// <c>DebuggerHidden</c>: its <c>Reset</c> throws <c>NotSupportedException</c>, which no
    /// iterator anyone wrote uses. A closure class brings in the lambdas referenced and not
    /// its constructor. Burst's wrapper is read on the way to the copy and makes no part, while a
    /// method of the wrapper asked about is its own first part and reaches no copy, since the copy
    /// holds the code of the method Burst compiles, which the wrapper only calls.
    /// </para>
    /// <para>
    /// These are the rules of ILSpy's <c>CSharpDecompiler.GetCodeMappingInfo</c>, which ILens
    /// does not ask, since its <c>ReadCodeMappingInfo</c> loses or misplaces code wherever an
    /// instruction names a generated method through a reference and not through its
    /// definition, as it does in a generic type and in a generic method. A call is followed only
    /// to a method definition, so not to a local function of a generic type. An address is not
    /// followed when it names a method specification, as for a lambda that is a generic method
    /// itself. An address taken through a member reference is followed only into a class nested
    /// in the type of the code being read, so not from an iterator's or async method's class to
    /// a lambda's class beside it; and where it is followed, every method of that class is
    /// connected, so the first method of a type that takes a lambda of the shared class
    /// <c>&lt;&gt;c</c> gets all of that class's lambdas. With an ILSpy whose map has none of
    /// these faults, <see cref="AttributeToSource"/> and <see cref="FindUsedSymbols"/> can take
    /// a method's parts from that map and this reading can go.
    /// Library behavior, read in ICSharpCode.Decompiler 11.3.0.10298: <c>ReadCodeMappingInfo</c>
    /// reads as it did in 9.1.0.7988, where the faults were measured. The cases: GenericShapeTests.
    /// </para>
    /// <para>
    /// A method the compiler added only to pass a call on (see <see cref="Proxies"/>) is no
    /// part, although the decompiler shows its call in the member: the attributes on it are the
    /// compiler's, and what carries an attribute is reported by the member whose parts hold
    /// it. What such a method names is counted for its callers where the code is read.
    /// </para>
    /// </remarks>
    public IReadOnlyList<IMethod> MethodParts(IMethod method) => GeneratedFor(method, writtenOnly: true);

    /// <summary>
    /// What the code of <paramref name="method"/>, a method this assembly defines, uses, its
    /// lambdas, local functions and iterator or async body included
    /// (<see cref="MethodUseScanner"/>). Thread-safe — reads method bodies, so the call
    /// serializes against the decompiler through <c>_decompilerLock</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The scan resolves in the decompiler's type system, over the reference files its search
    /// found, so a member of a referenced assembly prints with what only its definition says,
    /// such as <c>out</c> for a parameter, wherever the reference search found the assembly.
    /// The results are read after the call without <c>_decompilerLock</c>, as
    /// <see cref="ReadExternalBases"/> reads that type system.
    /// </para>
    /// <para>
    /// That type system reads by the rules of the C# version the decompiler writes
    /// (<see cref="CreateSettings"/>), which in ICSharpCode.Decompiler 11.2 differ from a type
    /// system's default rules only in first-class span conversions, and a parameter's keyword
    /// depends on neither, since <see cref="ParameterPassing"/> takes it from the metadata row.
    /// A type system of the scan's own with the default rules, built at the first call and
    /// kept, answers alike: in each of 111,752 calls on methods and properties over nine
    /// assemblies, among them System.Private.CoreLib 10.0.15 and a game's main assembly, and it
    /// cost 2.6 to 2.7 MB on the latter (measured 2026-11-13).
    /// One built for each call answers the same and took four times as long over a large
    /// assembly, 101 s against 24 s for 9,130 calls (measured 2026-10-11).
    /// </para>
    /// </remarks>
    public IReadOnlyList<ISymbol> FindUsedSymbols(IMethod method)
    {
        if (method.ParentModule != TypeSystem.MainModule || method.MetadataToken.Kind != HandleKind.MethodDefinition)
            return [];

        lock (_decompilerLock)
        {
            // A lambda asked about by its own name was written in an accessor, whose property's
            // backing field it reads as the accessor does.
            var owner = SourceMethodOf(method, []).AccessorOwner;
            return [.. MethodUseScanner.Scan(_decompiler.TypeSystem.MainModule, BodiesReadForUses(method), _calls,
                owner?.MetadataToken ?? default).Select(WithModifiers)];
        }
    }

    /// <summary>
    /// <paramref name="used"/>, or where it is a method or field this assembly defines whose
    /// signature carries a modifier, such as C++/CLI's <c>modopt(IsConst)</c>, the same member
    /// read in ILens's own type system, so that uses writes it as every other answer does. The
    /// decompiler's type system drops such modifiers, and ILens's keeps them
    /// (<see cref="ReferenceFormatter.FormatTypeRef(IType)"/> says why they are written).
    /// </summary>
    /// <remarks>
    /// Library behavior, read in ICSharpCode.Decompiler 11.3.0.10298: the decompiler's type system
    /// reads a parameter of C++/CLI's <c>modopt(IsConst)</c> as the type without it, while
    /// ILSpyX's LoadedAssembly builds ILens's own with KeepModifiers;
    /// FrameworkTests.Uses_WritesACPlusPlusFunctionWithItsParametersMarkers_AsFindMethodsDoes
    /// shows it.
    /// A member of another assembly, and a member of a generic class as the code names it with
    /// type arguments, keep the decompiler's reading, since ILens's own type system loads no
    /// reference and its members carry no substitution of the decompiler's.
    /// </remarks>
    private ISymbol WithModifiers(ISymbol used)
    {
        if (used is MethodUseScanner.CompilerUse compiler)
            return WithModifiers(compiler.Symbol) is var written && written != compiler.Symbol
                ? new MethodUseScanner.CompilerUse(written, compiler.ShownInCode)
                : used;
        if (used is not IMember { ParentModule: var module, MetadataToken: var token } member
            || member is SpecializedMember
            || module != _decompiler.TypeSystem.MainModule
            || token.Kind is not (HandleKind.MethodDefinition or HandleKind.FieldDefinition))
            return used;
        var own = ((MetadataModule)TypeSystem.MainModule).ResolveEntity(token) as IMember;
        var signature = own is IMethod ownMethod
            ? ownMethod.Parameters.Select(parameter => parameter.Type).Append(ownMethod.ReturnType)
            : own is not null ? [own.ReturnType] : [];
        return signature.Any(CarriesModifier) ? own : used;
    }

    /// <summary>
    /// True where <paramref name="type"/> or a type it is built from carries a modifier C# writes
    /// as no keyword (<see cref="ReferenceFormatter.IsKeywordModifier"/>), which the answers write.
    /// </summary>
    private static bool CarriesModifier(IType type) => type switch
    {
        ModifiedType modified => !ReferenceFormatter.IsKeywordModifier(modified.Modifier) || CarriesModifier(modified.ElementType),
        TypeWithElementType decorated => CarriesModifier(decorated.ElementType),
        ParameterizedType constructed => constructed.TypeArguments.Any(CarriesModifier),
        FunctionPointerType pointer => pointer.ParameterTypes.Append(pointer.ReturnType).Any(CarriesModifier),
        _ => false,
    };

    /// <summary>
    /// The lines that decompiled code, or lines of it, end with for the calls in
    /// <paramref name="bodies"/>, methods of this assembly, whose keyword for an argument passed
    /// by reference ILens did not read (<see cref="UnknownKeywords"/>), or null where there is
    /// none. The decompiler writes such an argument with <c>ref</c>, or with the keyword of a
    /// method of the same name and signature on a class of the same name that another library
    /// declares, and the code itself does not show which. Calls the compiler added, which the
    /// decompiled code does not show, are left out. Thread-safe.
    /// </summary>
    public string NotCheckedKeywordsInCode(IEnumerable<MethodDefinitionHandle> bodies)
    {
        IReadOnlyList<ISymbol> used;
        lock (_decompilerLock)
        {
            used = MethodUseScanner.Scan(_decompiler.TypeSystem.MainModule, bodies.Distinct().ToList(), _calls, default);
        }
        var shown = used.Select(symbol => symbol is MethodUseScanner.CompilerUse { ShownInCode: true } compiler ? compiler.Symbol : symbol);
        return UnknownKeywords.Lines(this, shown.OfType<IMethod>(),
            on => $"whether the keyword of an argument passed by reference to a method of {on} is the one it declares");
    }

    /// <summary>
    /// The method bodies <see cref="FindUsedSymbols"/> reads for <paramref name="method"/>: its
    /// parts, and each proxy they call, which is read with them since the call it passes on is
    /// one the method's source writes. None for a method of another assembly. Thread-safe.
    /// </summary>
    public IReadOnlyList<MethodDefinitionHandle> BodiesReadForUses(IMethod method)
    {
        if (method.ParentModule != TypeSystem.MainModule || method.MetadataToken.Kind != HandleKind.MethodDefinition)
            return [];

        lock (_decompilerLock)
        {
            var parts = MethodParts(method).Select(part => (MethodDefinitionHandle)part.MetadataToken).ToList();
            var passedOn = Proxies()
                .Where(proxy => !parts.Contains(proxy.Key) && proxy.Value.Callers.Any(calling => parts.Contains(calling.Body)))
                .Select(proxy => proxy.Key);
            return [.. parts, .. passedOn];
        }
    }

    /// <summary>
    /// <see cref="MethodUnit"/>, or with <paramref name="writtenOnly"/> <see cref="MethodParts"/>:
    /// one walk over the IL from <paramref name="method"/> through the generated methods it
    /// leads to, which the two read by different rules.
    /// </summary>
    private IReadOnlyList<IMethod> GeneratedFor(IMethod method, bool writtenOnly)
    {
        var module = (MetadataModule)TypeSystem.MainModule;
        if (method.ParentModule != module || method.MetadataToken.IsNil
            || method.MetadataToken.Kind != HandleKind.MethodDefinition
            || method.DeclaringTypeDefinition is not { } declaringType)
            return [method];

        lock (_decompilerLock)
        {
            var metadata = _peFile.Metadata;
            var owner = OwnerOf(declaringType);
            var unit = new List<IMethod>();
            var queued = new HashSet<MethodDefinitionHandle>();
            var visitedTypes = new HashSet<TypeDefinitionHandle>();
            var queue = new Queue<MethodDefinitionHandle>();
            var asked = (MethodDefinitionHandle)method.MetadataToken;
            Enqueue(asked);
            // The body being read, which F#'s code joins where it is the code's origin.
            var reading = default(MethodDefinitionHandle);
            // Methods of F#'s classes that MethodParts reads for the F# code they reach and makes no
            // parts (see VisitFSharp).
            var readOnly = new HashSet<MethodDefinitionHandle>();

            while (queue.Count > 0)
            {
                var handle = queue.Dequeue();
                reading = handle;
                if (!readOnly.Contains(handle))
                {
                    // A method of Burst's wrapper is read on the way to the copy and makes no part,
                    // unless it is the method asked about, which is always the first part.
                    var part = module.GetDefinition(handle);
                    if (handle == asked || part.DeclaringTypeDefinition is not { } partType || !CompilerGeneratedFilter.IsBurstWrapper(partType))
                        unit.Add(part);
                }

                var definition = metadata.GetMethodDefinition(handle);
                if (definition.RelativeVirtualAddress == 0)
                    continue;
                try
                {
                    var reader = _peFile.GetMethodBody(definition.RelativeVirtualAddress).GetILReader();
                    while (reader.RemainingBytes > 0)
                    {
                        var opCode = reader.DecodeOpCode();
                        if (writtenOnly)
                        {
                            ReadWritten(opCode, ref reader, definition.GetDeclaringType());
                            continue;
                        }
                        switch (opCode)
                        {
                            case ILOpCode.Call or ILOpCode.Callvirt or ILOpCode.Newobj or ILOpCode.Jmp
                                or ILOpCode.Ldftn or ILOpCode.Ldvirtftn:
                                VisitMethod(MetadataTokenHelpers.EntityHandleOrNil(reader.ReadInt32()));
                                break;
                            case ILOpCode.Ldfld or ILOpCode.Ldflda or ILOpCode.Stfld
                                or ILOpCode.Ldsfld or ILOpCode.Ldsflda or ILOpCode.Stsfld:
                                VisitType(FieldOwner(MetadataTokenHelpers.EntityHandleOrNil(reader.ReadInt32())));
                                break;
                            case ILOpCode.Ldtoken:
                                var token = MetadataTokenHelpers.EntityHandleOrNil(reader.ReadInt32());
                                if (token.Kind is HandleKind.MethodDefinition or HandleKind.MethodSpecification)
                                    VisitMethod(token);
                                else if (token.Kind is HandleKind.FieldDefinition)
                                    VisitType(FieldOwner(token));
                                else if (token.Kind is HandleKind.MemberReference)
                                {
                                    VisitMethod(token);
                                    VisitType(FieldOwner(token));
                                }
                                else
                                    VisitType(TypeOf(token));
                                break;
                            case ILOpCode.Box or ILOpCode.Castclass or ILOpCode.Cpobj or ILOpCode.Initobj
                                or ILOpCode.Isinst or ILOpCode.Ldelem or ILOpCode.Ldelema or ILOpCode.Ldobj
                                or ILOpCode.Mkrefany or ILOpCode.Newarr or ILOpCode.Refanyval or ILOpCode.Sizeof
                                or ILOpCode.Stelem or ILOpCode.Stobj or ILOpCode.Unbox or ILOpCode.Unbox_any
                                or ILOpCode.Constrained:
                                VisitType(TypeOf(MetadataTokenHelpers.EntityHandleOrNil(reader.ReadInt32())));
                                break;
                            default:
                                reader.SkipOperand(opCode);
                                break;
                        }
                    }
                }
                catch (BadImageFormatException)
                {
                    // A body the metadata reader cannot decode still counts by its disassembly;
                    // only the generated code it would lead to is not reached.
                }
            }
            return unit;

            void Enqueue(MethodDefinitionHandle handle)
            {
                if (queued.Add(handle))
                    queue.Enqueue(handle);
            }

            // One instruction as MethodParts reads it, in code that readIn declares.
            void ReadWritten(ILOpCode opCode, ref BlobReader reader, TypeDefinitionHandle readIn)
            {
                switch (opCode)
                {
                    case ILOpCode.Call or ILOpCode.Callvirt:
                        var called = MethodOf(MetadataTokenHelpers.EntityHandleOrNil(reader.ReadInt32()));
                        if (called.IsNil)
                            break;
                        if (IsFSharpLiftedFunction(called))
                            VisitFSharp(called);
                        else if (IsLocalFunction(called) || IsBurstStep(called, readIn))
                            Enqueue(called);
                        break;
                    case ILOpCode.Ldftn:
                        // An address of F#'s code joins as a call to it does, where the body being
                        // read is its origin.
                        var taken = MethodOf(MetadataTokenHelpers.EntityHandleOrNil(reader.ReadInt32()));
                        if (taken.IsNil)
                            break;
                        var takenIn = metadata.GetMethodDefinition(taken).GetDeclaringType();
                        if (IsFSharpLiftedFunction(taken))
                            VisitFSharp(taken);
                        else if (IsFSharpClass(takenIn))
                            VisitFSharp(takenIn);
                        else if (IsGenerated(taken))
                            Enqueue(taken);
                        break;
                    case ILOpCode.Newobj or ILOpCode.Stfld:
                        var token = MetadataTokenHelpers.EntityHandleOrNil(reader.ReadInt32());
                        var constructor = MethodOf(token);
                        var created = constructor.IsNil ? FieldOwner(token) : metadata.GetMethodDefinition(constructor).GetDeclaringType();
                        if (IsFSharpClass(created))
                            VisitFSharp(created);
                        else
                            VisitStateMachine(created, readIn);
                        break;
                    case ILOpCode.Ldfld or ILOpCode.Ldflda or ILOpCode.Ldsfld or ILOpCode.Ldsflda or ILOpCode.Stsfld:
                        var touched = FieldOwner(MetadataTokenHelpers.EntityHandleOrNil(reader.ReadInt32()));
                        if (IsFSharpClass(touched))
                            VisitFSharp(touched);
                        break;
                    case ILOpCode.Initobj:
                        var initialized = TypeOf(MetadataTokenHelpers.EntityHandleOrNil(reader.ReadInt32()));
                        if (IsFSharpClass(initialized))
                            VisitFSharp(initialized);
                        break;
                    default:
                        reader.SkipOperand(opCode);
                        break;
                }
            }

            // Burst's way from a method it compiles to the copy of its code: the method calls its
            // wrapper's Invoke, of a class nested in the method's type, which calls the copy, a method
            // of that type. The wrapper is read and makes no part (see the queue above), the copy is a
            // part. Read from the rows, and a name only where the nesting fits. A walk that starts in
            // the wrapper, asked about one of its methods, takes no step to the copy: the copy holds
            // the code of the method Burst compiles, which the wrapper only calls.
            bool IsBurstStep(MethodDefinitionHandle called, TypeDefinitionHandle readIn)
            {
                var calledIn = metadata.GetMethodDefinition(called).GetDeclaringType();
                if (metadata.GetTypeDefinition(calledIn).GetDeclaringType() == readIn)
                    return CompilerGeneratedFilter.IsBurstWrapper(metadata, calledIn);
                return reading != asked
                    && metadata.GetTypeDefinition(readIn).GetDeclaringType() == calledIn
                    && CompilerGeneratedFilter.IsBurstWrapper(metadata, readIn)
                    && CompilerGeneratedFilter.IsBurstManagedCopy(metadata, called);
            }

            // Read from the type's row, so that a walk over C# or Visual Basic code builds no type
            // for the test.
            bool IsFSharpClass(TypeDefinitionHandle type) =>
                !type.IsNil && CompilerGeneratedFilter.IsFSharpClass(metadata, type);

            // A class F# generates, or a function it lifted out of another, joins where the body
            // being read is its origin (FSharpOrigins), wherever F# nests it: of a class, the
            // methods that hold written code, or in MethodUnit all of them. Code that reaches it
            // without creating it, as a method of the class itself, does not join it again.
            // MethodParts reads a class's other methods too, its constructors and the plumbing F#
            // marks [CompilerGenerated], for the F# code they reach, which FSharpOrigins counts
            // them for, and makes them no parts: the Specialize<a> of a generic inner function's
            // class creates the class whose Invoke holds the function's code.
            void VisitFSharp(EntityHandle code)
            {
                if (!FSharpOrigins().TryGetValue(code, out var origin) || origin != reading)
                    return;
                if (code.Kind == HandleKind.MethodDefinition)
                {
                    Enqueue((MethodDefinitionHandle)code);
                    return;
                }
                var type = (TypeDefinitionHandle)code;
                if (!visitedTypes.Add(type))
                    return;
                foreach (var nestedMethod in metadata.GetTypeDefinition(type).GetMethods())
                {
                    if (writtenOnly && !queued.Contains(nestedMethod)
                        && !CompilerGeneratedFilter.IsShownApart(module.GetDefinition(nestedMethod)))
                        readOnly.Add(nestedMethod);
                    Enqueue(nestedMethod);
                }
            }

            bool IsLocalFunction(MethodDefinitionHandle handle)
            {
                if (!_localFunctions.TryGetValue(handle, out var local))
                    _localFunctions[handle] = local =
                        ICSharpCode.Decompiler.IL.Transforms.LocalFunctionDecompiler.IsLocalFunctionMethod(_peFile, handle);
                return local;
            }

            bool IsGenerated(MethodDefinitionHandle handle)
            {
                if (!_generatedMethods.TryGetValue(handle, out var generated))
                    _generatedMethods[handle] = generated =
                        CompilerGeneratedFilter.IsCompilerGenerated(module.GetDefinition(handle));
                return generated;
            }

            // An iterator's or async method's class joins when the type the code is read in
            // declares it, with the methods that hold the body: not its accessors, and not the
            // ones marked DebuggerHidden.
            void VisitStateMachine(TypeDefinitionHandle handle, TypeDefinitionHandle readIn)
            {
                if (handle.IsNil)
                    return;
                var type = metadata.GetTypeDefinition(handle);
                if (type.GetDeclaringType() != readIn || !IsStateMachineClass(handle) || !visitedTypes.Add(handle))
                    return;
                foreach (var nestedMethod in type.GetMethods())
                {
                    var nested = module.GetDefinition(nestedMethod);
                    if (nested.AccessorOwner is null && !nested.HasAttribute(KnownAttribute.DebuggerHidden))
                        Enqueue(nestedMethod);
                }
            }

            // A generated class that implements the interface the runtime drives an iterator
            // or an async method through.
            bool IsStateMachineClass(TypeDefinitionHandle handle)
            {
                if (_stateMachineClasses.TryGetValue(handle, out var stateMachine))
                    return stateMachine;
                stateMachine = CompilerGeneratedFilter.IsCompilerGenerated(module.GetDefinition(handle))
                    && metadata.GetTypeDefinition(handle).GetInterfaceImplementations().Any(implementation =>
                        metadata.GetInterfaceImplementation(implementation).Interface.GetFullTypeName(metadata).ReflectionName
                            is "System.Collections.IEnumerator" or "System.Runtime.CompilerServices.IAsyncStateMachine");
                return _stateMachineClasses[handle] = stateMachine;
            }

            // A generated method this module defines joins, and the class that declares the method
            // may join with it.
            void VisitMethod(EntityHandle token)
            {
                var handle = MethodOf(token);
                if (handle.IsNil)
                    return;
                var declaring = metadata.GetMethodDefinition(handle).GetDeclaringType();
                var liftedFunction = IsFSharpLiftedFunction(handle);
                if (liftedFunction || IsFSharpClass(declaring))
                {
                    VisitFSharp(liftedFunction ? handle : declaring);
                    return;
                }
                if (!_joinsUnit.TryGetValue(handle, out var joins))
                {
                    var target = module.GetDefinition(handle);
                    _joinsUnit[handle] = joins = CompilerGeneratedFilter.IsCompilerGenerated(target);
                }
                if (joins)
                    Enqueue(handle);
                VisitType(metadata.GetMethodDefinition(handle).GetDeclaringType());
            }

            // A generated class nested in the method's own type joins with all its methods, and a
            // class F# generates where the body being read creates it.
            void VisitType(TypeDefinitionHandle handle)
            {
                if (IsFSharpClass(handle))
                {
                    VisitFSharp(handle);
                    return;
                }
                if (handle.IsNil || !visitedTypes.Add(handle))
                    return;
                if (!_classOwners.TryGetValue(handle, out var classOwner))
                {
                    var type = module.GetDefinition(handle);
                    _classOwners[handle] = classOwner =
                        type.DeclaringTypeDefinition is null || type.Name == "<>c"
                        || !CompilerGeneratedFilter.IsCompilerGenerated(type)
                            ? null
                            : OwnerOf(type);
                }
                if (classOwner is null || !classOwner.Equals(owner))
                    return;
                foreach (var nestedMethod in metadata.GetTypeDefinition(handle).GetMethods())
                    Enqueue(nestedMethod);
            }
        }
    }

    /// <summary>
    /// The method a token names, when this module defines it. A reference to a method of a
    /// generic type is looked up by name, which is unique for a generated method, and is not
    /// followed for any other. Called under <c>_decompilerLock</c>.
    /// </summary>
    private MethodDefinitionHandle MethodOf(EntityHandle token)
    {
        switch (token.Kind)
        {
            case HandleKind.MethodDefinition:
                return (MethodDefinitionHandle)token;
            case HandleKind.MethodSpecification:
                return MethodOf(_peFile.Metadata.GetMethodSpecification((MethodSpecificationHandle)token).Method);
            case HandleKind.MemberReference:
                var referenceHandle = (MemberReferenceHandle)token;
                if (!_referencedMethods.TryGetValue(referenceHandle, out var referenced))
                    _referencedMethods[referenceHandle] = referenced = ReferencedMethod(referenceHandle);
                return referenced;
            default:
                return default;
        }
    }

    private MethodDefinitionHandle ReferencedMethod(MemberReferenceHandle handle)
    {
        var metadata = _peFile.Metadata;
        var reference = metadata.GetMemberReference(handle);
        if (reference.GetKind() != MemberReferenceKind.Method)
            return default;
        var type = TypeOf(reference.Parent);
        if (type.IsNil)
            return default;
        var name = metadata.GetString(reference.Name);
        if (!name.StartsWith('<') && !name.Contains('@')
            && !CompilerGeneratedFilter.IsCompilerGenerated(((MetadataModule)TypeSystem.MainModule).GetDefinition(type)))
            return default;
        foreach (var candidate in metadata.GetTypeDefinition(type).GetMethods())
            if (metadata.StringComparer.Equals(metadata.GetMethodDefinition(candidate).Name, name))
                return candidate;
        return default;
    }

    private TypeDefinitionHandle FieldOwner(EntityHandle token)
    {
        var metadata = _peFile.Metadata;
        return token.Kind switch
        {
            HandleKind.FieldDefinition => metadata.GetFieldDefinition((FieldDefinitionHandle)token).GetDeclaringType(),
            HandleKind.MemberReference
                when metadata.GetMemberReference((MemberReferenceHandle)token).GetKind() == MemberReferenceKind.Field
                => TypeOf(metadata.GetMemberReference((MemberReferenceHandle)token).Parent),
            _ => default,
        };
    }

    /// <summary>
    /// The type a token names, when this module defines it: the type itself, or the generic
    /// type an instantiation of it is built from. Called under <c>_decompilerLock</c>.
    /// </summary>
    private TypeDefinitionHandle TypeOf(EntityHandle token)
    {
        switch (token.Kind)
        {
            case HandleKind.TypeDefinition:
                return (TypeDefinitionHandle)token;
            case HandleKind.TypeSpecification:
                var specification = (TypeSpecificationHandle)token;
                if (!_instantiatedTypes.TryGetValue(specification, out var instantiated))
                    _instantiatedTypes[specification] = instantiated = InstantiatedType(specification);
                return instantiated;
            default:
                return default;
        }
    }

    private TypeDefinitionHandle InstantiatedType(TypeSpecificationHandle handle)
    {
        var metadata = _peFile.Metadata;
        var blob = metadata.GetBlobReader(metadata.GetTypeSpecification(handle).Signature);
        if (blob.ReadSignatureTypeCode() != SignatureTypeCode.GenericTypeInstance
            || blob.ReadSignatureTypeCode() != SignatureTypeCode.TypeHandle)
            return default;
        var generic = blob.ReadTypeHandle();
        return generic.Kind == HandleKind.TypeDefinition ? (TypeDefinitionHandle)generic : default;
    }

    /// <summary>
    /// A method that only passes a call on, which the code that calls it stands for.
    /// </summary>
    /// <param name="Callers">
    /// The bodies that call the proxy from a place where the decompiler shows the proxy's call
    /// instead, each with the number of such calls.
    /// </param>
    /// <param name="AddressTaken">
    /// True when an instruction takes the proxy's address or its token. The decompiler then
    /// still shows the proxy's own code, as a lambda or a local function.
    /// </param>
    private sealed record Proxy(IReadOnlyList<(MethodDefinitionHandle Body, int Calls)> Callers, bool AddressTaken);

    /// <summary>
    /// The proxies of the assembly: each method the compiler generated that only passes its
    /// arguments on to one call, and that some code calls. Called under <c>_decompilerLock</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The C# compiler adds such a method, named <c>&lt;&gt;n__0</c> and so on, for a call through
    /// <c>base.</c> in code it moves into another class: a lambda that captures a local, an
    /// iterator and an async method. From there the call cannot be made, so the moved code
    /// calls the added method, which makes it. A local function that only passes a call on has
    /// the same shape. The decompiler shows a call of such a method as the call the method
    /// makes, <c>base.Open(width)</c>, and the method itself nowhere. Read as the compiler
    /// emitted it, the proxy would be a member of its own that nobody wrote: the member the
    /// call is written in would not be a user of the base method, and the base method not
    /// among what that member uses.
    /// </para>
    /// <para>
    /// A method is a proxy by the test of ILSpy's <c>ProxyCallReplacer</c>, so that what is
    /// counted here is what the decompiled code shows: an instance method the compiler generated
    /// whose body passes <c>this</c> and its parameters, in order, to one non-virtual call of an
    /// instance method that is no constructor and takes as many parameters, and a call of it
    /// counts when the calling code lies in the proxy's class or in a class nested in it. The
    /// test goes by this shape, not by the method's name. Where it and ILSpy's ever disagree,
    /// <c>call_sites</c> shows it: the calls counted and the calls found in the decompiled code
    /// then differ.
    /// Library behavior, read in ICSharpCode.Decompiler 11.3.0.10298: <c>ProxyCallReplacer</c>
    /// tests a method as described. The cases: BaseCallTests.
    /// </para>
    /// </remarks>
    private Dictionary<MethodDefinitionHandle, Proxy> Proxies()
    {
        if (_proxies is not null)
            return _proxies;

        var metadata = _peFile.Metadata;
        var shaped = metadata.MethodDefinitions.Where(PassesOneCallOn).ToHashSet();
        if (shaped.Count == 0)
            return _proxies = [];

        var callers = new Dictionary<MethodDefinitionHandle, List<(MethodDefinitionHandle Body, int Calls)>>();
        var addressTaken = new HashSet<MethodDefinitionHandle>();
        foreach (var handle in metadata.MethodDefinitions)
        {
            var definition = metadata.GetMethodDefinition(handle);
            if (definition.RelativeVirtualAddress == 0)
                continue;

            Dictionary<MethodDefinitionHandle, int> calls = null;
            try
            {
                var reader = _peFile.GetMethodBody(definition.RelativeVirtualAddress).GetILReader();
                while (reader.RemainingBytes > 0)
                {
                    var opCode = reader.DecodeOpCode();
                    switch (opCode)
                    {
                        case ILOpCode.Call or ILOpCode.Callvirt:
                            var called = MethodOf(MetadataTokenHelpers.EntityHandleOrNil(reader.ReadInt32()));
                            if (!called.IsNil && shaped.Contains(called)
                                && LiesIn(definition.GetDeclaringType(), metadata.GetMethodDefinition(called).GetDeclaringType()))
                            {
                                calls ??= [];
                                calls[called] = calls.GetValueOrDefault(called) + 1;
                            }
                            break;
                        case ILOpCode.Ldftn or ILOpCode.Ldvirtftn or ILOpCode.Ldtoken:
                            var taken = MethodOf(MetadataTokenHelpers.EntityHandleOrNil(reader.ReadInt32()));
                            if (!taken.IsNil && shaped.Contains(taken))
                                addressTaken.Add(taken);
                            break;
                        default:
                            reader.SkipOperand(opCode);
                            break;
                    }
                }
            }
            catch (BadImageFormatException)
            {
                // What the body calls up to the point where it breaks off counts.
            }

            if (calls is null)
                continue;
            foreach (var (called, count) in calls)
            {
                if (!callers.TryGetValue(called, out var calling))
                    callers[called] = calling = [];
                calling.Add((handle, count));
            }
        }
        return _proxies = callers.ToDictionary(
            entry => entry.Key, entry => new Proxy(entry.Value, addressTaken.Contains(entry.Key)));

        // True when type is container or is nested in it, at any depth.
        bool LiesIn(TypeDefinitionHandle type, TypeDefinitionHandle container)
        {
            for (; !type.IsNil; type = metadata.GetTypeDefinition(type).GetDeclaringType())
            {
                if (type == container)
                    return true;
            }
            return false;
        }
    }

    /// <summary>
    /// True for a method with the shape of a proxy (see <see cref="Proxies"/>): the compiler
    /// generated it, and its body loads <c>this</c> and each parameter in order, makes one
    /// non-virtual call of an instance method with as many parameters that is no constructor,
    /// and returns, directly or through a local as a debug build writes it.
    /// </summary>
    private bool PassesOneCallOn(MethodDefinitionHandle handle)
    {
        var metadata = _peFile.Metadata;
        var definition = metadata.GetMethodDefinition(handle);
        if ((definition.Attributes & System.Reflection.MethodAttributes.Static) != 0
            || definition.RelativeVirtualAddress == 0)
            return false;
        try
        {
            var reader = _peFile.GetMethodBody(definition.RelativeVirtualAddress).GetILReader();
            var parameters = ParameterCount(definition.Signature);
            var loaded = 0;
            var opCode = Next(ref reader);
            while (ArgumentLoaded(opCode, ref reader) is { } index)
            {
                if (index != loaded++)
                    return false;
                opCode = Next(ref reader);
            }
            if (loaded != parameters + 1 || opCode != ILOpCode.Call
                || !IsInstanceCallWith(MetadataTokenHelpers.EntityHandleOrNil(reader.ReadInt32()), parameters))
                return false;

            opCode = Next(ref reader);
            if (opCode is >= ILOpCode.Stloc_0 and <= ILOpCode.Stloc_3 or ILOpCode.Stloc_s or ILOpCode.Stloc)
            {
                // A debug build stores the result, jumps to the next instruction and loads it.
                reader.SkipOperand(opCode);
                opCode = Next(ref reader);
                if (opCode is ILOpCode.Br_s or ILOpCode.Br)
                {
                    if ((opCode == ILOpCode.Br_s ? reader.ReadSByte() : reader.ReadInt32()) != 0)
                        return false;
                    opCode = Next(ref reader);
                }
                if (opCode is not (>= ILOpCode.Ldloc_0 and <= ILOpCode.Ldloc_3 or ILOpCode.Ldloc_s or ILOpCode.Ldloc))
                    return false;
                reader.SkipOperand(opCode);
                opCode = Next(ref reader);
            }
            return opCode == ILOpCode.Ret && reader.RemainingBytes == 0
                && handle.IsCompilerGeneratedOrIsInCompilerGeneratedClass(metadata);
        }
        catch (BadImageFormatException)
        {
            return false;
        }

        // The next instruction that is no nop, or a nop at the body's end.
        static ILOpCode Next(ref BlobReader reader)
        {
            while (reader.RemainingBytes > 0)
            {
                var opCode = reader.DecodeOpCode();
                if (opCode != ILOpCode.Nop)
                    return opCode;
            }
            return ILOpCode.Nop;
        }

        // The index of the argument an instruction loads, or null for any other instruction.
        static int? ArgumentLoaded(ILOpCode opCode, ref BlobReader reader) => opCode switch
        {
            >= ILOpCode.Ldarg_0 and <= ILOpCode.Ldarg_3 => opCode - ILOpCode.Ldarg_0,
            ILOpCode.Ldarg_s => reader.ReadByte(),
            ILOpCode.Ldarg => reader.ReadUInt16(),
            _ => null,
        };

        int ParameterCount(BlobHandle signature)
        {
            var blob = metadata.GetBlobReader(signature);
            if (blob.ReadSignatureHeader().IsGeneric)
                blob.ReadCompressedInteger();
            return blob.ReadCompressedInteger();
        }

        bool IsInstanceCallWith(EntityHandle token, int parameters)
        {
            if (token.Kind == HandleKind.MethodSpecification)
                token = metadata.GetMethodSpecification((MethodSpecificationHandle)token).Method;
            BlobHandle signature;
            StringHandle name;
            switch (token.Kind)
            {
                case HandleKind.MethodDefinition:
                    var called = metadata.GetMethodDefinition((MethodDefinitionHandle)token);
                    (signature, name) = (called.Signature, called.Name);
                    break;
                case HandleKind.MemberReference:
                    var reference = metadata.GetMemberReference((MemberReferenceHandle)token);
                    (signature, name) = (reference.Signature, reference.Name);
                    break;
                default:
                    return false;
            }
            return metadata.GetBlobReader(signature).ReadSignatureHeader().IsInstance
                && !metadata.StringComparer.Equals(name, ".ctor")
                && ParameterCount(signature) == parameters;
        }
    }

    /// <summary>
    /// The bodies whose decompiled code shows the code of <paramref name="body"/>: the body
    /// itself, and for a proxy the bodies that call it, with the proxy itself only when its
    /// address is taken (see <see cref="Proxies"/>). Called under <c>_decompilerLock</c>.
    /// </summary>
    private IEnumerable<MethodDefinitionHandle> BodiesShowing(MethodDefinitionHandle body)
    {
        if (!Proxies().TryGetValue(body, out var proxy))
            return [body];
        var callers = proxy.Callers.Select(calling => calling.Body);
        return proxy.AddressTaken ? callers.Prepend(body) : callers;
    }

    /// <summary>
    /// The type whose code <paramref name="type"/> was generated for: the type itself unless the
    /// compiler generated it, otherwise the nearest type around it that it did not generate, and
    /// for a class F# generates, the owner of the code that creates it (<see cref="FSharpOrigins"/>).
    /// Called under <c>_decompilerLock</c>.
    /// </summary>
    private ITypeDefinition OwnerOf(ITypeDefinition type) => OwnerOf(type, steps: 0);

    private ITypeDefinition OwnerOf(ITypeDefinition type, int steps)
    {
        var owner = type;
        while (owner.DeclaringTypeDefinition is { } outer && CompilerGeneratedFilter.IsCompilerGenerated(owner))
        {
            if (CompilerGeneratedFilter.IsFSharpClass(owner) && OriginOf(owner, steps) is { } origin)
                return OwnerOfCode(origin, steps + 1);
            owner = outer;
        }
        return owner;
    }

    /// <summary>
    /// The type whose code the code of <paramref name="method"/> belongs to: the owner of its
    /// type, and for a function F# lifted out of another, the owner of the code that calls it.
    /// Called under <c>_decompilerLock</c>.
    /// </summary>
    private ITypeDefinition OwnerOfCode(IMethod method, int steps = 0) =>
        CompilerGeneratedFilter.IsFSharpLiftedFunction(method) && OriginOf(method, steps) is { } origin
            ? OwnerOfCode(origin, steps + 1)
            : OwnerOf(method.DeclaringTypeDefinition, steps);

    // How many origins a walk follows at most, against code that creates or calls itself.
    private const int MostOrigins = 64;

    /// <summary>
    /// The method whose code creates <paramref name="code"/>, a class F# generates, or calls it, a
    /// function F# lifted out of another (<see cref="FSharpOrigins"/>); null for any other entity
    /// and past <see cref="MostOrigins"/> steps. Called under <c>_decompilerLock</c>.
    /// </summary>
    private IMethod OriginOf(IEntity code, int steps)
    {
        var main = (MetadataModule)TypeSystem.MainModule;
        return steps < MostOrigins && code.ParentModule is MetadataModule module && module.MetadataFile == main.MetadataFile
            && FSharpOrigins().TryGetValue(code.MetadataToken, out var origin)
                ? main.GetDefinition(origin)
                : null;
    }

    /// <summary>
    /// For each class F# generates and each function it lifted out of another, the method whose
    /// code creates the class or calls the function, through which written code reaches it; one
    /// that no other code reaches has none. Called under <c>_decompilerLock</c>.
    /// </summary>
    /// <remarks>
    /// F# nests the class of a lambda, a closure, a sequence, task or object expression in a
    /// module, in a class or in the startup class of a file, which need not be the type of the
    /// function it was written in: a lambda in a method of a class nested in a module gets a class
    /// nested in the module, and FSharp.Build 10.0.404's <c>FSharp.Build.Fsc.splitAndWsTrim</c>
    /// one nested in <c>&lt;StartupCode$FSharp-Build&gt;.$Fsc</c>. The code that creates the class
    /// tells the function: <c>newobj</c> of its constructor, a load or store of one of its fields,
    /// as of its cached instance <c>@_instance</c> or of a task's state machine on the stack,
    /// <c>initobj</c> of it, or <c>ldftn</c> of one of its methods, as for a delegate made of a
    /// lambda that captures nothing, whose static <c>Invoke</c> FSharp.Core 10.0.404's
    /// <c>ResumableCode.Yield</c> takes the address of without creating the class. Code of the
    /// class itself, as a sequence's <c>GetFreshEnumerator</c>, which makes a fresh copy, does
    /// not count. An assembly without such a class or function is not read.
    /// <para>
    /// Written code, a method that is neither a lifted function nor in an F# class, comes first:
    /// the first written method in the method table that reaches a class or function is its
    /// origin. From what written code reaches, F#'s code is followed breadth first, each class or
    /// function the origin of what it reaches, so that every origin leads back to the function
    /// the code was written in. Taking the first caller in the table instead fails for two inner
    /// functions written in a lambda that call each other: F# writes the functions it lifts out
    /// at the end of a module's methods and a lambda's class after them, so each function is the
    /// other's first caller. Code that no written code reaches keeps the first method in the
    /// table that reaches it.
    /// </para>
    /// <para>
    /// The pass reads the classes from their rows and resolves only the calls whose names hold
    /// '@', as every lifted function's does, so that it builds no type it does not need: on
    /// FSharp.Compiler.Service 10.0.404 it adds 3.8 MB to the host and takes 98 ms, where building
    /// every type and resolving every call added 25.4 MB and took 177 ms.
    /// </para>
    /// </remarks>
    private Dictionary<EntityHandle, MethodDefinitionHandle> FSharpOrigins()
    {
        if (_fsharpOrigins is not null)
            return _fsharpOrigins;

        var metadata = _peFile.Metadata;
        var classes = metadata.TypeDefinitions
            .Where(handle => CompilerGeneratedFilter.IsFSharpClass(metadata, handle))
            .ToHashSet();
        var lifted = metadata.MethodDefinitions.Where(IsFSharpLiftedFunction).ToHashSet();
        var origins = new Dictionary<EntityHandle, MethodDefinitionHandle>();
        if (classes.Count == 0 && lifted.Count == 0)
            return _fsharpOrigins = origins;

        // What each method of F#'s code reaches, in the order of the method table, and the
        // classes and functions to follow it from, which written code reached first.
        var generated = new List<(MethodDefinitionHandle Method, List<EntityHandle> Reached)>();
        var reachedBy = new Dictionary<MethodDefinitionHandle, List<EntityHandle>>();
        var followed = new Queue<EntityHandle>();
        foreach (var handle in metadata.MethodDefinitions)
        {
            var definition = metadata.GetMethodDefinition(handle);
            if (definition.RelativeVirtualAddress == 0)
                continue;
            var readIn = definition.GetDeclaringType();
            var reached = new List<EntityHandle>();
            try
            {
                var reader = _peFile.GetMethodBody(definition.RelativeVirtualAddress).GetILReader();
                while (reader.RemainingBytes > 0)
                {
                    var opCode = reader.DecodeOpCode();
                    switch (opCode)
                    {
                        case ILOpCode.Newobj:
                            Created(MethodOwner(MetadataTokenHelpers.EntityHandleOrNil(reader.ReadInt32())));
                            break;
                        case ILOpCode.Call or ILOpCode.Callvirt or ILOpCode.Ldftn:
                            var named = MetadataTokenHelpers.EntityHandleOrNil(reader.ReadInt32());
                            var called = LiftedCandidate(named);
                            if (!called.IsNil && called != handle && lifted.Contains(called))
                                reached.Add(called);
                            else if (opCode == ILOpCode.Ldftn)
                                Created(MethodOwner(named));
                            break;
                        case ILOpCode.Ldfld or ILOpCode.Ldflda or ILOpCode.Stfld
                            or ILOpCode.Ldsfld or ILOpCode.Ldsflda or ILOpCode.Stsfld:
                            Created(FieldOwner(MetadataTokenHelpers.EntityHandleOrNil(reader.ReadInt32())));
                            break;
                        case ILOpCode.Initobj:
                            Created(TypeOf(MetadataTokenHelpers.EntityHandleOrNil(reader.ReadInt32())));
                            break;
                        default:
                            reader.SkipOperand(opCode);
                            break;
                    }
                }
            }
            catch (BadImageFormatException)
            {
                // What the body names up to the point where it breaks off counts.
            }
            if (reached.Count == 0)
                continue;
            if (lifted.Contains(handle) || InClass(readIn))
            {
                generated.Add((handle, reached));
                reachedBy[handle] = reached;
                continue;
            }
            foreach (var code in reached)
            {
                if (origins.TryAdd(code, handle))
                    followed.Enqueue(code);
            }

            void Created(TypeDefinitionHandle type)
            {
                if (!type.IsNil && classes.Contains(type) && !LiesIn(readIn, type))
                    reached.Add(type);
            }
        }
        while (followed.Count > 0)
        {
            var code = followed.Dequeue();
            foreach (var method in MethodsOf(code))
            {
                if (!reachedBy.TryGetValue(method, out var reached))
                    continue;
                foreach (var next in reached)
                {
                    if (origins.TryAdd(next, method))
                        followed.Enqueue(next);
                }
            }
        }
        foreach (var (method, reached) in generated)
        {
            foreach (var code in reached)
                origins.TryAdd(code, method);
        }
        return _fsharpOrigins = origins;

        // Is the type, or a type around it, a class F# generates?
        bool InClass(TypeDefinitionHandle type)
        {
            for (; !type.IsNil; type = metadata.GetTypeDefinition(type).GetDeclaringType())
            {
                if (classes.Contains(type))
                    return true;
            }
            return false;
        }

        // The methods that hold the code of a class or of a lifted function.
        IEnumerable<MethodDefinitionHandle> MethodsOf(EntityHandle code) => code.Kind == HandleKind.MethodDefinition
            ? [(MethodDefinitionHandle)code]
            : metadata.GetTypeDefinition((TypeDefinitionHandle)code).GetMethods();

        // The method a call names where it can be a lifted function. A reference whose name
        // holds no '@' is not resolved, since resolving it can build its type.
        MethodDefinitionHandle LiftedCandidate(EntityHandle token) => token.Kind switch
        {
            HandleKind.MethodDefinition => (MethodDefinitionHandle)token,
            HandleKind.MethodSpecification =>
                LiftedCandidate(metadata.GetMethodSpecification((MethodSpecificationHandle)token).Method),
            HandleKind.MemberReference
                when CompilerGeneratedFilter.NameHoldsAt(metadata, metadata.GetMemberReference((MemberReferenceHandle)token).Name)
                => MethodOf(token),
            _ => default,
        };

        bool LiesIn(TypeDefinitionHandle type, TypeDefinitionHandle container)
        {
            for (; !type.IsNil; type = metadata.GetTypeDefinition(type).GetDeclaringType())
            {
                if (type == container)
                    return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Is the method a function F# lifted out of another
    /// (<see cref="CompilerGeneratedFilter.IsFSharpLiftedFunction(IMethod)"/>)? One whose name
    /// holds no '@' is none, which its row tells without building the method, so a walk over C#
    /// or Visual Basic code builds nothing for the test. Called under <c>_decompilerLock</c>.
    /// </summary>
    private bool IsFSharpLiftedFunction(MethodDefinitionHandle handle) =>
        CompilerGeneratedFilter.NameHoldsAt(_peFile.Metadata, _peFile.Metadata.GetMethodDefinition(handle).Name)
        && CompilerGeneratedFilter.IsFSharpLiftedFunction(((MetadataModule)TypeSystem.MainModule).GetDefinition(handle));

    /// <summary>
    /// The type that declares the method a token names, when this module defines it: for a
    /// method of an instantiation, the generic type. Called under <c>_decompilerLock</c>.
    /// </summary>
    private TypeDefinitionHandle MethodOwner(EntityHandle token)
    {
        var metadata = _peFile.Metadata;
        return token.Kind switch
        {
            HandleKind.MethodDefinition => metadata.GetMethodDefinition((MethodDefinitionHandle)token).GetDeclaringType(),
            HandleKind.MethodSpecification => MethodOwner(metadata.GetMethodSpecification((MethodSpecificationHandle)token).Method),
            HandleKind.MemberReference => TypeOf(metadata.GetMemberReference((MemberReferenceHandle)token).Parent),
            _ => default,
        };
    }

    /// <summary>
    /// Decode a type's or method's custom attributes straight from metadata, tolerating the
    /// cross-assembly-enum failure that empties ILSpy's high-level
    /// <c>IAttribute.FixedArguments</c> (see <see cref="LenientAttributeReader"/>).
    /// Returns an empty list for any other symbol, and when the symbol carries no real
    /// metadata handle.
    /// </summary>
    public IReadOnlyList<LenientAttributeReader.DecodedAttribute> ReadCustomAttributesLenient(
        IEntity entity)
    {
        var metadata = _peFile.Metadata;
        var token = entity.MetadataToken;
        if (token.IsNil)
            return Array.Empty<LenientAttributeReader.DecodedAttribute>();
        return token.Kind switch
        {
            HandleKind.TypeDefinition => LenientAttributeReader.ReadAttributes(
                metadata, metadata.GetTypeDefinition((TypeDefinitionHandle)token).GetCustomAttributes()),
            HandleKind.MethodDefinition => LenientAttributeReader.ReadAttributes(
                metadata, metadata.GetMethodDefinition((MethodDefinitionHandle)token).GetCustomAttributes()),
            _ => Array.Empty<LenientAttributeReader.DecodedAttribute>(),
        };
    }

    /// <summary>
    /// Enumerate every type in the main module that implements <paramref name="interfaceType"/>,
    /// directly or transitively. Synthesized in-process because ILSpyX ships member-level
    /// <c>Implemented By</c> analyzers (per method, property, event) but no type-level
    /// equivalent. Includes derived interfaces alongside concrete classes and structs —
    /// they are also "types whose base set contains this interface", which is the most
    /// useful framing for the cross-ref question. <c>PassedOver</c> holds the classes whose base
    /// types cannot all be read (<see cref="TypeWalker.UndecodableIn"/>), which may implement it.
    /// </summary>
    public (IReadOnlyList<ISymbol> Types, IReadOnlyList<UnreadBase> PassedOver) FindImplementingTypes(
        ITypeDefinition interfaceType)
    {
        // ReflectionName, not FullName: it carries the generic arity, so IComparable and
        // IComparable<T> are told apart.
        var target = interfaceType.ReflectionName;
        var results = new List<ISymbol>();
        var passedOver = new Dictionary<string, UnreadBase>(StringComparer.Ordinal);
        foreach (var type in TypeSystem.MainModule.TypeDefinitions)
        {
            // Equals, not ==: the type system is uncached, so every lookup hands out a new
            // object for the same type, and a reference comparison never matches.
            if (type.Equals(interfaceType))
                continue;
            if (TypeWalker.PassedOver(type, out var cause))
                passedOver.TryAdd(cause.ReflectionName, UnreadBase.Undecodable(cause));
            else if (Decoding.Walked(type.GetAllBaseTypeDefinitions()).Any(b => b.ReflectionName == target))
                results.Add(type);
        }
        return (results, [.. passedOver.Values]);
    }

    /// <summary>
    /// The extension methods of this assembly whose receiver is <paramref name="type"/> or a
    /// construction of it, passed by value or by reference, or a type parameter whose constraints
    /// name it (<see cref="TypeWalker.ListedUnder"/>), from the resolver's table, which takes a
    /// Visual Basic module's and an F# class's as well (<see cref="SymbolResolver.ExtensionMethods"/>).
    /// A method for a base type or an interface of the type is not listed: the list names the
    /// methods written for exactly this type, and the lookup by name finds the others. Through
    /// System.String or System.Span`1 that leaves out the methods for the read-only span C# 14
    /// converts the type to, and no line says where they are listed, since the lookup by name
    /// finds them as well.
    /// </summary>
    /// <remarks>
    /// ILSpyX's "Extension Methods" analyzer is not run. It looks only in the classes ILSpy marks
    /// as holding extension methods, the static ones, and compares the receiver's definition,
    /// which a receiver passed by reference does not have.
    /// </remarks>
    public IReadOnlyList<ISymbol> FindExtensionMethods(ITypeDefinition type)
    {
        var module = (MetadataModule)TypeSystem.MainModule;
        return Resolver.ExtensionMethods
            .Select(handle => module.GetDefinition(handle))
            // Equals, not ==: the type system is uncached, and Equals checks the metadata row and file.
            .Where(method => TypeWalker.ListedUnder(method).Any(listed => type.Equals(listed.GetDefinition())))
            .ToList<ISymbol>();
    }

    /// <summary>
    /// The members of this assembly that override <paramref name="member"/>, a method, an
    /// accessor, a property or an event, directly or through further overrides: each member
    /// of its kind and name whose chain of overridden members, read by
    /// <see cref="Overriding"/>, reaches it. An accessor is answered with the accessors and the
    /// methods without a property or event row that override it, and a property or an event also
    /// with the classes whose such methods override one of its accessors, each by one method.
    /// </summary>
    /// <remarks>
    /// ILSpyX's "Overridden By" analyzers are not asked. They take a member for an override by
    /// its flags, which leaves out one that overrides with a more specific return type, and
    /// they list it under every base member of its name and parameters, also under one that a
    /// member declared anew between the two hides. They look at a type's methods without its
    /// accessors, so an accessor has no overrides for them.
    /// </remarks>
    /// <returns>
    /// The overrides, and the classes passed over whose base types cannot all be read
    /// (<see cref="TypeWalker.UndecodableIn"/>), which may derive from the member's class.
    /// </returns>
    public (IReadOnlyList<ISymbol> Members, IReadOnlyList<UnreadBase> PassedOver) FindOverrides(IMember member)
    {
        var asked = member.MemberDefinition;
        // Most members asked about are not virtual, and nothing overrides one that is not, one
        // that is sealed or one of a class nothing derives from. Without this test every such
        // question walks every type, which takes 87 % more time over the methods of a large
        // assembly than the analyzers do, which are not run for such a member (measured on
        // 2026-10-13).
        if (asked.DeclaringTypeDefinition is not { Kind: not TypeKind.Interface, IsSealed: false } declaring
            || !Overriding.IsVirtual(asked)
            || Overriding.IsSealed(asked))
            return ([], []);

        var results = new List<ISymbol>();
        var passedOver = new Dictionary<string, UnreadBase>(StringComparer.Ordinal);
        foreach (var type in TypeSystem.MainModule.TypeDefinitions)
        {
            if (TypeWalker.PassedOver(type, out var cause))
            {
                passedOver.TryAdd(cause.ReflectionName, UnreadBase.Undecodable(cause));
                continue;
            }
            // Equals, not ==: the type system hands out a new object for the same type.
            if (type.Equals(declaring)
                || !Decoding.Walked(type.GetNonInterfaceBaseTypes()).Any(baseType => declaring.Equals(baseType.GetDefinition())))
                continue;

            results.AddRange(MembersOfKind(type, asked)
                .Where(candidate => candidate.Name == asked.Name && Reaches(candidate, asked)));

            // A property or event can be overridden by methods without its row, as the F# compiler
            // writes an object expression's property. Such a class is listed once, by the first
            // such method that overrides one of its accessors, the getter's for a property that
            // has one, as a class that declares the property is listed once.
            if (asked is IProperty or IEvent
                && AccessorsOf(asked).SelectMany(accessor => type.DeclaredMethods()
                    .Where(method => method.Name == accessor.Name && Reaches(method, accessor))).FirstOrDefault() is { } first)
                results.Add(first);
        }
        return (results, [.. passedOver.Values]);

        static bool Reaches(IMember candidate, IMember asked) =>
            Overriding.OverriddenMembers(candidate).Any(overridden => overridden.MemberDefinition.Equals(asked));
    }

    /// <summary>
    /// The members <paramref name="type"/> declares that are of the kind <paramref name="like"/>
    /// is: its methods, its accessors, its properties or its events. An accessor's are the
    /// methods as well, since a method without a property or event row, as the F# compiler
    /// writes an object expression's property, overrides an accessor by its name.
    /// </summary>
    private static IEnumerable<IMember> MembersOfKind(ITypeDefinition type, IMember like) => like switch
    {
        IMethod { IsAccessor: true } => AccessorsOf(type).Concat(type.DeclaredMethods()),
        IMethod => type.DeclaredMethods(),
        IProperty => type.Properties,
        IEvent => type.Events,
        _ => [],
    };

    /// <summary>The accessors of the properties and events <paramref name="type"/> declares.</summary>
    private static IEnumerable<IMethod> AccessorsOf(ITypeDefinition type) =>
        type.Properties.SelectMany(AccessorsOf).Concat(type.Events.SelectMany(AccessorsOf));

    /// <summary>The accessors of <paramref name="member"/>, a property or an event.</summary>
    private static IEnumerable<IMethod> AccessorsOf(IMember member) =>
        (member switch
        {
            IProperty property => new[] { property.Getter, property.Setter },
            IEvent @event => [@event.AddAccessor, @event.RemoveAccessor, @event.InvokeAccessor],
            _ => [],
        }).Where(accessor => accessor is not null);

    /// <summary>
    /// The methods that read, or that write, <paramref name="field"/>, a field this assembly
    /// defines, found by <see cref="FieldAccessScanner"/>: among <paramref name="within"/>, methods
    /// this assembly defines, where it is given, and among all methods otherwise. Thread-safe —
    /// reads method bodies, so the call serializes against the decompiler through
    /// <c>_decompilerLock</c>.
    /// </summary>
    public IReadOnlyList<FieldAccessScanner.Access> FindFieldAccesses(IField field, FieldAccessScanner.AccessKind kind,
        IEnumerable<IMethod> within = null)
    {
        lock (_decompilerLock)
        {
            var module = (MetadataModule)TypeSystem.MainModule;
            var metadata = _peFile.Metadata;
            var definition = field.MemberDefinition.MetadataToken;
            var named = new Dictionary<EntityHandle, bool>();
            // A method that receives the field's address is named as the decompiler's type system
            // reads its declaration, as uses names it.
            var decompilerModule = (MetadataModule)_decompiler.TypeSystem.MainModule;
            var scanner = new FieldAccessScanner(_peFile, module, NamesTheField,
                (caller, token) => _calls.ReadCall(decompilerModule, caller, token));
            return within is null
                ? scanner.Find(kind)
                : scanner.Find(kind, within.Select(method => (MethodDefinitionHandle)method.MetadataToken));

            // Code names a field of a generic type through a reference row, Box<T>::Item, even
            // inside the type itself; such a row names the field when it resolves to it.
            bool NamesTheField(EntityHandle token)
            {
                if (token == definition)
                    return true;
                if (token.Kind != HandleKind.MemberReference)
                    return false;
                if (!named.TryGetValue(token, out var names))
                    named[token] = names = ResolvesToTheField(token);
                return names;
            }

            bool ResolvesToTheField(EntityHandle token)
            {
                if (!metadata.StringComparer.Equals(metadata.GetMemberReference((MemberReferenceHandle)token).Name, field.Name))
                    return false;
                try
                {
                    Decoding.CheckRow(module, token);
                    return module.ResolveEntity(token, default) is IField resolved
                        && resolved.MemberDefinition.MetadataToken == definition
                        && resolved.ParentModule == module;
                }
                catch (Exception e) when (Decoding.Failed(e))
                {
                    return false;
                }
            }
        }
    }

    /// <summary>
    /// Everything that uses <paramref name="type"/>, a type this assembly defines, and what
    /// carries an attribute that may name it (<see cref="TypeUsageScanner.UsersOf"/>).
    /// Thread-safe — resolves metadata through the type system, so the call serializes against
    /// the decompiler through <c>_decompilerLock</c>.
    /// </summary>
    public (IReadOnlyList<ISymbol> Users, IReadOnlyList<AttributeCarriers.Undecided> Undecided) FindTypeUsers(
        ITypeDefinition type)
    {
        lock (_decompilerLock)
        {
            return TypeUsageScanner.UsersOf(_peFile, (MetadataModule)TypeSystem.MainModule, type, BodiesShowing, Around);
        }

        // The type around an entity on the way out from a user: the type that declares it, and
        // for F#'s code the type whose code creates or calls it.
        ITypeDefinition Around(IEntity entity) => entity switch
        {
            IMethod method when CompilerGeneratedFilter.IsFSharpLiftedFunction(method) => OwnerOfCode(method),
            ITypeDefinition nested when CompilerGeneratedFilter.IsFSharpClass(nested) => OwnerOf(nested),
            _ => entity.DeclaringTypeDefinition,
        };
    }

    /// <summary>
    /// The assembly and the module, each when it carries an attribute of <paramref name="type"/>
    /// (<see cref="GlobalAttributeTarget.Carrying"/>). Thread-safe — resolves metadata through
    /// the type system, so the call serializes against the decompiler through
    /// <c>_decompilerLock</c>.
    /// </summary>
    public IReadOnlyList<ISymbol> FindGlobalAttributeTargets(ITypeDefinition type)
    {
        lock (_decompilerLock)
        {
            return GlobalAttributeTarget.Carrying((MetadataModule)TypeSystem.MainModule, type);
        }
    }

    /// <summary>
    /// What carries an attribute of the class <paramref name="isTheClass"/> knows by name that the
    /// compiler stores outside the attribute rows (<see cref="CompilerStoredAttributes"/>).
    /// Thread-safe — resolves metadata through the type system, so the call serializes against
    /// the decompiler through <c>_decompilerLock</c>.
    /// </summary>
    public CompilerStoredAttributes.Found FindStoredAttributes(Func<FullTypeName, bool> isTheClass)
    {
        lock (_decompilerLock)
        {
            return CompilerStoredAttributes.Of((MetadataModule)TypeSystem.MainModule, isTheClass);
        }
    }

    /// <summary>
    /// What carries such an attribute that was given a value of the enum <paramref name="isTheEnum"/>
    /// knows by name (<see cref="CompilerStoredAttributes.GivenTheEnum"/>). Thread-safe, as
    /// <see cref="FindStoredAttributes"/> is.
    /// </summary>
    public CompilerStoredAttributes.Found FindStoredEnumUses(Func<FullTypeName, bool> isTheEnum)
    {
        lock (_decompilerLock)
        {
            return CompilerStoredAttributes.GivenTheEnum((MetadataModule)TypeSystem.MainModule, isTheEnum);
        }
    }

    /// <summary>
    /// The classes of the security attributes the assembly carries that are the class
    /// <paramref name="isTheClass"/> knows by name or derive from it, as an answer names a type:
    /// each can set a member that class declares. A class that was not found, or whose base types
    /// cannot be decoded, counts as deriving from the two classes of the framework that security
    /// attributes derive from. Thread-safe, as <see cref="FindStoredAttributes"/> is.
    /// </summary>
    public IReadOnlyList<string> SecurityAttributesWithMembersOf(Func<FullTypeName, bool> isTheClass)
    {
        lock (_decompilerLock)
        {
            return [.. CompilerStoredAttributes.SecurityClasses(TypeSystem.MainModule.MetadataFile.Metadata)
                .Select(name => new FullTypeName(name))
                .Where(name => isTheClass(name) || Derives(name))
                .Select(ReferenceFormatter.FormatTypeName)
                .Order(StringComparer.Ordinal)];
        }

        bool Derives(FullTypeName name)
        {
            try
            {
                if (_decompiler.TypeSystem.FindType(name).GetDefinition() is { } found)
                    return Decoding.Walked(found.GetAllBaseTypeDefinitions())
                        .Any(baseType => isTheClass(baseType.FullTypeName));
            }
            catch (Exception e) when (Decoding.Failed(e))
            {
                // Its base types are as unknown as those of a class that was not found.
            }
            return isTheClass(new FullTypeName("System.Security.Permissions.SecurityAttribute"))
                || isTheClass(new FullTypeName("System.Security.Permissions.CodeAccessSecurityAttribute"));
        }
    }

    /// <summary>
    /// What carries the attributes applied through <paramref name="constructor"/>, a constructor
    /// this assembly defines (<see cref="AttributeCarriers.AppliedThrough"/>). Applying an
    /// attribute uses one of its constructors, and no method body shows that use. Thread-safe —
    /// resolves metadata through the type system, so the call serializes against the decompiler
    /// through <c>_decompilerLock</c>.
    /// </summary>
    public IReadOnlyList<ISymbol> FindAttributeCarriers(IMethod constructor)
    {
        lock (_decompilerLock)
        {
            var module = (MetadataModule)TypeSystem.MainModule;
            return AttributeCarriers.Of(module, AttributeCarriers.AppliedThrough(module, constructor)).ToList();
        }
    }

    /// <summary>
    /// How many attributes are applied through one of <paramref name="constructors"/>, each a
    /// constructor this assembly defines, counting those <see cref="FindAttributeCarriers"/>
    /// names a carrier for. Thread-safe, as that method is.
    /// </summary>
    public int CountAttributeUses(IEnumerable<IMethod> constructors)
    {
        lock (_decompilerLock)
        {
            var module = (MetadataModule)TypeSystem.MainModule;
            return constructors.Sum(constructor =>
                AttributeCarriers.Count(module, AttributeCarriers.AppliedThrough(module, constructor)));
        }
    }

    /// <summary>
    /// What carries the attributes that set <paramref name="member"/>, a field or property
    /// this assembly defines, by name, as in <c>[Label(Text = "x")]</c>
    /// (<see cref="NamedArgumentScan"/>), and what carries those whose bytes did not decide
    /// whether they set it. Such an attribute writes the member, and no method body shows it.
    /// Thread-safe — resolves metadata through the type system, so the call serializes against
    /// the decompiler through <c>_decompilerLock</c>.
    /// </summary>
    public (IReadOnlyList<ISymbol> Carriers, IReadOnlyList<AttributeCarriers.Undecided> Undecided)
        FindNamedArgumentCarriers(IMember member)
    {
        lock (_decompilerLock)
        {
            if (NamedArgumentsFor(member) is not { } scan)
                return ([], []);
            var module = (MetadataModule)TypeSystem.MainModule;
            var key = NamedArgumentScan.KeyOf(member);
            // An attribute stored outside the attribute rows sets fields of its own class.
            var stored = CompilerStoredAttributes
                .Of(module, member.MemberDefinition.DeclaringTypeDefinition.FullTypeName.Equals)
                .Carriers.Where(attribute => attribute.Sets?.Contains(key) == true)
                .Select(attribute => attribute.Carrier);
            return ([.. AttributeCarriers.Of(module, scan.Sets(key)), .. stored], scan.UndecidedOn(key));
        }
    }

    /// <summary>
    /// How many attributes set one of <paramref name="members"/> by name, each a field or
    /// property this assembly defines, counting those <see cref="FindNamedArgumentCarriers"/>
    /// names a carrier for. Thread-safe, as that method is.
    /// </summary>
    public int CountNamedArgumentUses(IEnumerable<IMember> members)
    {
        lock (_decompilerLock)
        {
            var module = (MetadataModule)TypeSystem.MainModule;
            return members.Sum(member => NamedArgumentsFor(member) is { } scan
                ? AttributeCarriers.Count(module, scan.Sets(NamedArgumentScan.KeyOf(member)))
                : 0);
        }
    }

    /// <summary>
    /// The scan for the attributes that set <paramref name="member"/> by name, or null for a
    /// member no attribute can set that way: one that is static, or whose class is no attribute
    /// class. A class with a base class that could not be read may be one. Called under
    /// <c>_decompilerLock</c>.
    /// </summary>
    private NamedArgumentScan NamedArgumentsFor(IMember member)
    {
        if (member.IsStatic || member is not (IField or IProperty)
            || member.MemberDefinition.DeclaringTypeDefinition is not { } declaring
            || declaring.ParentModule != TypeSystem.MainModule)
            return null;
        var (derives, unread) = DerivesFromAttribute(declaring);
        if (!derives && unread is null)
            return null;
        return NamedArgumentScan.ForMember(
            (MetadataModule)TypeSystem.MainModule, _decompiler.TypeSystem.MainModule, member);
    }

    /// <summary>
    /// Answer a question about a type this assembly references but does not define, from this
    /// assembly's own metadata. Thread-safe — the scan serializes against the decompiler through
    /// <c>_decompilerLock</c>.
    /// </summary>
    public T ScanReferences<T>(SymbolResolver.ExternalTypeName type, Func<TypeUsageScanner, T> question)
    {
        lock (_decompilerLock)
        {
            return question(new TypeUsageScanner(
                _peFile, (MetadataModule)TypeSystem.MainModule, type, _decompiler.TypeSystem.MainModule, BodiesShowing,
                _calls));
        }
    }

    /// <summary>
    /// Release every file this host opened: each assembly in ILSpyX's list, read whole into
    /// memory, which is the inspected one alone, since the ILSpyX analyzers ILens runs look a
    /// reference up in the list without loading it, and over which the decompiler is built; the
    /// decompiler's own copy of a Windows Runtime file; and each referenced assembly the
    /// decompiler resolved, or the host's hold on it where it lies under an allowed root (<see cref="ReferenceImages"/>). Called by
    /// <see cref="AssemblyHostRegistry"/> once it closes the host, which it does only while no
    /// call holds it. Idempotent — a second Dispose call is a no-op.
    /// Calling tool methods on a disposed host is a programming error.
    /// </summary>
    public void Dispose()
    {
        lock (_decompilerLock)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var assembly in _assemblyList.GetAssemblies())
                (assembly.GetMetadataFileOrNull() as IDisposable)?.Dispose();
            if (_decompiler.TypeSystem.MainModule.MetadataFile != _peFile)
                (_decompiler.TypeSystem.MainModule.MetadataFile as IDisposable)?.Dispose();
            _references.Dispose();
        }
    }

    /// <summary>
    /// Resolves the assembly's references for the decompiler where the inner resolver finds them,
    /// asking it only for a name <see cref="PathGuard.AdmitsReferenceName"/> admits and taking a
    /// file only when <see cref="PathGuard.AdmitsReference"/> admits it. A file under an allowed
    /// root is taken from <paramref name="images"/>, which holds it in memory, and its stamp is
    /// recorded (<see cref="Stamps"/>); any other file is opened as the inner resolver opens one.
    /// <see cref="Dispose"/> lets go of both, and nothing else closes them. The decompiler resolves
    /// the assembly's references when it is built, with the assemblies that the type forwarders
    /// of each file it finds point to, but not those files' own references. A file the guard
    /// admits is then judged by two rules: where <paramref name="netRuntimes"/> refuses it, as a
    /// file of a .NET runtime's folder found for a .NET Framework assembly, the reference stays
    /// unresolved, and where <paramref name="framework"/> takes a file of the installed runtime in
    /// place of it, that file is taken instead.
    /// </summary>
    /// <remarks>
    /// Library behavior, read in ICSharpCode.Decompiler 11.3.0.10298: UniversalAssemblyResolver
    /// opens a file it resolves through a FileStream that shares the file for reading alone, under
    /// a PEFile with PEStreamOptions.Default, which keeps the stream open for lazy reads, as Load
    /// here does, so such a file stays open until the host is closed, and Windows refuses to write
    /// over it meanwhile. A file outside every allowed root is opened so, since no project's build
    /// writes over it; one under an allowed root is held in memory instead, so that a build can
    /// replace it while the host lives, and the registry compares it with its file at every call.
    /// The case: AfterALibraryItReferencesWasReplaced_TheSameServer_AnswersFromTheNewBuild in
    /// RebuiltAssemblyTests, whose copy over the library fails where it is opened as the inner
    /// resolver opens it.
    /// </remarks>
    private sealed class ReferenceResolver(
        UniversalAssemblyResolver inner, PathGuard guard, InstalledFramework framework, NetRuntimeFolders netRuntimes,
        ReferenceImages images)
        : IAssemblyResolver, IDisposable
    {
        private readonly List<MetadataFile> _opened = new();  // guards itself, _held and _disposed
        private readonly List<ReferenceImages.Hold> _held = new();
        private bool _disposed;

        public MetadataFile Resolve(IAssemblyReference reference)
        {
            if (!PathGuard.AdmitsReferenceName(reference.Name))
                return null;
            string installed = null;
            return Open(
                () =>
                {
                    var found = inner.FindAssemblyFile(reference);
                    // The rules below read the file and its folder, so a file the guard refuses,
                    // which Open refuses as well, is not read first.
                    if (found is null || !guard.AdmitsReference(found))
                        return found;
                    if (netRuntimes?.Refuse(found) == true)
                        return null;
                    installed = framework?.InPlaceOf(reference, found);
                    return installed ?? found;
                },
                () => installed is null ? inner.Resolve(reference) : Load(installed));
        }

        public MetadataFile ResolveModule(MetadataFile mainModule, string moduleName) =>
            PathGuard.AdmitsReferenceName(moduleName)
                ? Open(
                    () => Path.GetDirectoryName(mainModule.FileName) is { } directory
                        ? Path.Combine(directory, moduleName)
                        : null,
                    () => inner.ResolveModule(mainModule, moduleName))
                : null;

        public Task<MetadataFile> ResolveAsync(IAssemblyReference reference) =>
            Task.Run(() => Resolve(reference));

        public Task<MetadataFile> ResolveModuleAsync(MetadataFile mainModule, string moduleName) =>
            Task.Run(() => ResolveModule(mainModule, moduleName));

        public IDisposable BeginSnapshot() => inner.BeginSnapshot();

        /// <summary>
        /// The file <paramref name="find"/> names, when <see cref="PathGuard.AdmitsReference"/>
        /// admits it: taken from the images where it lies under an allowed root, and otherwise
        /// opened by <paramref name="open"/>. A file the process may not read leaves the reference
        /// unresolved, as the inner resolver leaves one it cannot open or parse: the decompiler
        /// does not catch what a resolver throws, so the exception would stop the host from being
        /// built and fail every tool on the assembly.
        /// </summary>
        private MetadataFile Open(Func<string> find, Func<MetadataFile> open)
        {
            try
            {
                if (find() is not { } file || !guard.AdmitsReference(file))
                    return null;
                if (!guard.Covers(file))
                    return Track(open());
                if (images.Take(file) is not { } hold)
                    return null;
                lock (_opened)
                {
                    if (!_disposed)
                    {
                        _held.Add(hold);
                        return hold.Library;
                    }
                }
                hold.Dispose();
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>
        /// The libraries this resolver took from under an allowed root, each with the stamp its
        /// file had before it was read, also one that could not be read, and without a stamp each
        /// of <paramref name="gone"/> it did not take, whose file was gone when the host it serves
        /// replaced the host that had read it.
        /// </summary>
        public ReferenceStamps Stamps(IReadOnlyList<string> gone)
        {
            lock (_opened)
                return new ReferenceStamps(_held.Select(hold => (hold.Path, hold.Stamp))
                    .Concat(gone.Select(path => (path, (FileStamp?)null))));
        }

        /// <summary>
        /// The file at <paramref name="path"/>, opened as the inner resolver opens a file it finds:
        /// one it cannot read or parse leaves the reference unresolved.
        /// </summary>
        private static MetadataFile Load(string path)
        {
            FileStream stream = null;
            try
            {
                stream = new FileStream(path, FileMode.Open, FileAccess.Read);
                return new PEFile(path, stream, System.Reflection.PortableExecutable.PEStreamOptions.Default,
                    MetadataReaderOptions.Default);
            }
            catch (Exception e) when (e is BadImageFormatException or IOException)
            {
                stream?.Dispose();
                return null;
            }
        }

        // A file opened after Dispose, by a resolution still running when the decompiler that
        // started it failed, is closed at once.
        private MetadataFile Track(MetadataFile file)
        {
            if (file is null)
                return null;
            lock (_opened)
            {
                if (!_disposed)
                {
                    _opened.Add(file);
                    return file;
                }
            }
            (file as IDisposable)?.Dispose();
            return null;
        }

        public void Dispose()
        {
            lock (_opened)
            {
                _disposed = true;
                foreach (var file in _opened)
                    (file as IDisposable)?.Dispose();
                _opened.Clear();
                foreach (var hold in _held)
                    hold.Dispose();
                _held.Clear();
            }
        }
    }

    /// <summary>
    /// For an assembly built for .NET Core or .NET 5 and later, the installed runtime's file to take
    /// in place of one the reference search found in an old framework's folder: one that holds a
    /// framework's core library, mscorlib.dll or System.Private.CoreLib.dll, but no .NET runtime as
    /// new as the assembly's, such as a Unity game's library folder or the .NET Framework's own.
    /// Such a folder's System.Runtime.dll is an old one that lacks classes a modern assembly names
    /// through it, such as AssemblyName and BindingFlags, and its netstandard.dll leads to its own
    /// mscorlib, so an assembly read against it is partly unresolved: its decompiled code writes
    /// numbers for flags and casts the code does not need, its inherited members are the old
    /// framework's, and a member loses the interface member it implements where the interface
    /// names a parameter's class through netstandard. The installed runtime's file is the one the
    /// search finds without the folder. A file the search found anywhere whose version is older
    /// than the one the reference asks for is taken from the installed runtime as well, since the
    /// runtime binds no older version to a reference: such as the .NET Framework's stand-ins in a
    /// folder without a core library, the .NET SDK's TestHostNetFramework, whose System.Runtime
    /// 4.x, read for a .NET 10 assembly, makes the decompiler fail on some of its methods. Other files of a
    /// folder without a core library, such as a framework-dependent application's, keep the
    /// search's choice, since the libraries it ships, such as System.Text.Json, can be newer than
    /// the installed runtime's; so does a file the installed runtime does not hold, such as a
    /// game's own, and every file of an assembly built for another target: one built for .NET
    /// Standard runs on either kind of framework and reads consistently against each.
    /// </summary>
    /// <remarks>
    /// A folder holds a runtime as new as the assembly's where it holds System.Private.CoreLib.dll
    /// and a System.Runtime.dll whose version is at least the highest one the assembly references,
    /// as the installed runtime's own folder, a self-contained application's and the folder of a
    /// game that runs on .NET do; for an assembly that references no System.Runtime,
    /// System.Private.CoreLib.dll alone.
    ///
    /// Library behavior, read in ICSharpCode.Decompiler 11.3.0.10298:
    /// for a .NET Core target UniversalAssemblyResolver looks in its search directories, the
    /// assembly's own and the allow-roots, before the installed shared runtime
    /// (DotNetCorePathFinder.TryResolveDotNetCore), and DotNetCorePathFinder.TryResolveDotNetCoreShared
    /// finds the runtime's file in the version folder that search takes. The case: ModernUser in
    /// FrameworkTests.
    /// </remarks>
    private sealed class InstalledFramework
    {
        private readonly Version _runtimeReferenced;
        private readonly Lazy<DotNetCorePathFinder> _installed;
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _oldFrameworks =
            new(PathGuard.PathComparer);
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Version> _versions =
            new(PathGuard.PathComparer);

        private InstalledFramework(Version runtimeReferenced, TargetFrameworkIdentifier identifier, Version version)
        {
            _runtimeReferenced = runtimeReferenced;
            _installed = new Lazy<DotNetCorePathFinder>(
                () => new DotNetCorePathFinder(identifier, version, "Microsoft.NETCore.App"));
        }

        /// <summary>
        /// The rule for an assembly with the target <paramref name="targetFramework"/>, as
        /// DetectTargetFrameworkId writes it, or null for a target that is not .NET Core. The
        /// target is read as UniversalAssemblyResolver reads it, which takes one without a version
        /// for the .NET Framework.
        /// </summary>
        public static InstalledFramework For(string targetFramework, MetadataReader metadata)
        {
            var parts = (targetFramework ?? "").Split(',');
            if (!parts[0].Trim().Equals(".NETCoreApp", StringComparison.OrdinalIgnoreCase))
                return null;
            Version version = null;
            foreach (var part in parts.Skip(1))
            {
                var pair = part.Trim().Split('=');
                if (pair.Length == 2 && pair[0].Trim().Equals("Version", StringComparison.OrdinalIgnoreCase)
                    && Version.TryParse(pair[1].TrimStart('v', 'V', ' ', '\t'), out var parsed))
                    version = new Version(parsed.Major, parsed.Minor, Math.Max(parsed.Build, 0));
            }
            if (version is null || version.Major == 0)
                return null;

            var runtimeReferenced = metadata.AssemblyReferences
                .Select(metadata.GetAssemblyReference)
                .Where(reference => metadata.StringComparer.Equals(reference.Name, "System.Runtime"))
                .Select(reference => reference.Version)
                .DefaultIfEmpty()
                .Max();
            var identifier = version.Major >= 5 ? TargetFrameworkIdentifier.NET : TargetFrameworkIdentifier.NETCoreApp;
            return new InstalledFramework(runtimeReferenced, identifier, version);
        }

        /// <summary>
        /// The installed runtime's file for <paramref name="reference"/> where it takes the place of
        /// <paramref name="found"/>, the file the reference search found, or null where that stands.
        /// </summary>
        public string InPlaceOf(IAssemblyReference reference, string found) =>
            found is not null && Path.GetDirectoryName(found) is { } directory
                && (_oldFrameworks.GetOrAdd(directory, IsOldFramework) || OlderThanAsked(reference, found))
                ? _installed.Value.TryResolveDotNetCoreShared(reference, out _)
                : null;

        /// <summary>
        /// Whether the file <paramref name="found"/> holds an assembly of a version older than the
        /// one <paramref name="reference"/> asks for. A file whose version cannot be read is not.
        /// </summary>
        private bool OlderThanAsked(IAssemblyReference reference, string found) =>
            reference.Version is { } asked
                && _versions.GetOrAdd(found, VersionOf) is { } held
                && held < asked;

        private static Version VersionOf(string file)
        {
            try
            {
                return System.Reflection.AssemblyName.GetAssemblyName(file).Version;
            }
            catch (Exception e) when (e is IOException or BadImageFormatException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>
        /// Whether <paramref name="directory"/> holds a framework's core library but no runtime as
        /// new as the assembly's, as the remarks of the class say.
        /// </summary>
        private bool IsOldFramework(string directory)
        {
            if (!File.Exists(Path.Combine(directory, "System.Private.CoreLib.dll")))
                return File.Exists(Path.Combine(directory, "mscorlib.dll"));
            if (_runtimeReferenced is null)
                return false;
            try
            {
                return System.Reflection.AssemblyName.GetAssemblyName(Path.Combine(directory, "System.Runtime.dll"))
                    .Version is not { } held || held < _runtimeReferenced;
            }
            catch (Exception e) when (e is IOException or BadImageFormatException or UnauthorizedAccessException)
            {
                return true;
            }
        }
    }

    /// <summary>
    /// For an assembly built for the .NET Framework, or for no target the search knows, that is not
    /// built against .NET, the folders of a .NET runtime, those that
    /// hold System.Private.CoreLib.dll, whose files the reference search is not to supply: they are
    /// .NET's, so a library the assembly ships with, such as System.Runtime.CompilerServices.Unsafe
    /// from its package, would be read as .NET declares it, <c>ref readonly</c> for the package's
    /// <c>in</c>, with nothing in the answer to say so. Refused, the reference stays unresolved, and
    /// the answers that miss its classes name the library as not loaded (UnreadLibrary). A file in
    /// the assembly's own folder or an allowed root, which the search looks at first, stands, as a
    /// self-contained .NET application's folder holds its runtime. An assembly that names
    /// System.Private.CoreLib, or System.Runtime without mscorlib, is built against .NET, whatever
    /// target the search reads for it, such as one written without a target framework attribute;
    /// one that names mscorlib is the .NET Framework's, also where it names System.Runtime through
    /// the facades a library for .NET Standard brings.
    /// </summary>
    /// <remarks>
    /// Library behavior, read in ICSharpCode.Decompiler 11.3.0.10298: UniversalAssemblyResolver,
    /// running on .NET, ends ResolveInternal, which such a target takes, after the search
    /// directories, the .NET Framework's folder and the Global Assembly Cache, in
    /// <c>GetSharedFrameworkDirectory() ?? GetRuntimeDirectory()</c>: the folder ILens runs from
    /// where it holds the runtime's libraries, as a build that is not a single file does, and
    /// otherwise the shared runtime of the installed .NET that DotNetCorePathFinder finds. The
    /// published single file holds no library in its folder and reads the installed .NET's. A .NET
    /// Core or .NET Standard target searches the installed runtime before it, and that folder
    /// serves it as a runtime of its kind. The case:
    /// AnAssemblyForNetFramework_CallingALibraryNotBesideIt_SaysTheLibraryWasNotLoaded in
    /// FrameworkTests.
    /// </remarks>
    private sealed class NetRuntimeFolders
    {
        private readonly IReadOnlyList<string> _searchedFirst;
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _runtimes =
            new(PathGuard.PathComparer);

        private NetRuntimeFolders(IReadOnlyList<string> searchedFirst) => _searchedFirst = searchedFirst;

        /// <summary>
        /// The rule for an assembly with the target <paramref name="targetFramework"/>, as
        /// DetectTargetFrameworkId writes it, and the references of <paramref name="metadata"/>,
        /// whose reference search looks first in <paramref name="searchedFirst"/>, or null where it
        /// does not apply.
        /// </summary>
        public static NetRuntimeFolders For(string targetFramework, MetadataReader metadata,
            IReadOnlyList<string> searchedFirst)
        {
            var identifier = (targetFramework ?? "").Split(',')[0].Trim();
            if (identifier.Equals(".NETCoreApp", StringComparison.OrdinalIgnoreCase)
                || identifier.Equals(".NETStandard", StringComparison.OrdinalIgnoreCase))
                return null;
            bool namesMscorlib = false, namesRuntime = false;
            foreach (var handle in metadata.AssemblyReferences)
            {
                var name = metadata.GetAssemblyReference(handle).Name;
                if (metadata.StringComparer.Equals(name, "System.Private.CoreLib"))
                    return null;
                namesMscorlib |= metadata.StringComparer.Equals(name, "mscorlib");
                namesRuntime |= metadata.StringComparer.Equals(name, "System.Runtime");
            }
            return namesRuntime && !namesMscorlib
                ? null
                : new NetRuntimeFolders(searchedFirst.Where(folder => folder is not null).Select(Normalized).ToList());
        }

        /// <summary>
        /// Whether <paramref name="found"/>, the file the reference search found, lies in a .NET
        /// runtime's folder that is none of the folders searched first.
        /// </summary>
        public bool Refuse(string found) =>
            Path.GetDirectoryName(found) is { } directory
                && Normalized(directory) is var folder
                && !_searchedFirst.Contains(folder, PathGuard.PathComparer)
                && _runtimes.GetOrAdd(folder, held => File.Exists(Path.Combine(held, "System.Private.CoreLib.dll")));

        private static string Normalized(string folder) =>
            Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    /// <summary>
    /// Resolves a reference to the file <paramref name="loaded"/>, a type system built over
    /// <see cref="ReferenceResolver"/>, holds for it, and opens nothing. A type system built
    /// over this one reads the files that resolver admitted and no others, and has none of its
    /// own to close.
    /// </summary>
    /// <remarks>
    /// A reference is matched by the file's name, as the reference search finds a file, and
    /// failing that by the name of the assembly in it.
    /// </remarks>
    private sealed class LoadedReferences(ICompilation loaded) : IAssemblyResolver
    {
        public MetadataFile Resolve(IAssemblyReference reference)
        {
            var modules = loaded.Modules.OfType<MetadataModule>().ToList();
            var found = modules.FirstOrDefault(module => Named(Path.GetFileNameWithoutExtension(module.MetadataFile.FileName)))
                ?? modules.FirstOrDefault(module => Named(module.AssemblyName));
            return found?.MetadataFile;

            bool Named(string name) => string.Equals(name, reference.Name, StringComparison.OrdinalIgnoreCase);
        }

        public MetadataFile ResolveModule(MetadataFile mainModule, string moduleName) =>
            loaded.Modules.OfType<MetadataModule>()
                .Select(module => module.MetadataFile)
                .FirstOrDefault(file => string.Equals(
                    Path.GetFileName(file.FileName), moduleName, StringComparison.OrdinalIgnoreCase));

        public Task<MetadataFile> ResolveAsync(IAssemblyReference reference) => Task.FromResult(Resolve(reference));

        public Task<MetadataFile> ResolveModuleAsync(MetadataFile mainModule, string moduleName) =>
            Task.FromResult(ResolveModule(mainModule, moduleName));

        /// <summary>Null: the resolver reads no directory, so it has nothing to hold.</summary>
        public IDisposable BeginSnapshot() => null;
    }
}
