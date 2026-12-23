using System.Reflection.Metadata;
using System.Runtime.CompilerServices;
using ICSharpCode.Decompiler.TypeSystem;

namespace ILens;

/// <summary>
/// What the methods an answer names were read from: the member reference rows of the inspected
/// assembly behind each method of the decompiler's type system whose keyword is unknown
/// (<see cref="ParameterPassing.KeywordIsUnknown"/>), so that the line an answer ends with for
/// such a method can give the reason of each library its calls name
/// (<see cref="UnreadLibrary.OfCalls"/>). Such a method shows neither its row nor that row's
/// library, since the class it stands on can be a class of the same name from another library:
/// the type system takes one where it did not find the library a call names. Where that class
/// does not declare the method, the type system makes one up for the call. Where it does, the
/// declaration is another library's and not the call's, so the answer names the method known from
/// the call's signature alone in its place (<see cref="CallSignatureMethod"/>). The scans hand each
/// method they resolve from a row to <c>Read</c> and name what it returns
/// (<see cref="MethodUseScanner"/>, <see cref="TypeUsageScanner.ReferencedMembers"/>), and each
/// host keeps a record of its own, since a row is a row of that host's assembly.
/// </summary>
/// <remarks>
/// The record goes by the method object, which it drops with the object. A declaration is one
/// object for every call that finds it, so it is never recorded: a call not read from it gets an
/// object of its own.
/// Library behavior, read in ICSharpCode.Decompiler 11.3.0.10298: <c>MetadataModule.ResolveMethod</c>
/// keeps no cache, and <c>ResolveMethodReference</c> makes a new method through
/// <c>CreateFakeMethod</c> each time it reads a row whose class does not declare the method, so
/// that one object stands for one row; <c>TypeProvider.GetTypeFromReference</c> takes a class
/// whose library is not loaded from the first loaded module that defines one of its name, and
/// <c>ResolveMethodReference</c> returns that class's declaration where one fits the row. The
/// cases: Uses_GivesEachCallOfOneMethodTheReasonOfItsOwnLibrary,
/// UsedBy_GivesTheReasonOfEachLibraryTheMembersRowsName,
/// Uses_WritesRefForTheCallThroughALibraryNotFound_WhenAnotherLibraryDeclaresTheMethod and
/// UsedBy_WritesRef_WhenARowOfTheMemberNamesALibraryNotFound in ByReferenceUseTests.
/// </remarks>
public sealed class CallRows
{
    private readonly ConditionalWeakTable<IMethod, IReadOnlyList<MemberReferenceHandle>> _rows = new();

    /// <summary>
    /// The method an answer names for a call read from <paramref name="row"/>, a member reference
    /// row of <paramref name="module"/>'s assembly, which the decompiler's type system resolved to
    /// <paramref name="resolved"/>: that method, or the method known from the call's signature
    /// alone where <paramref name="resolved"/> is a declaration of another library
    /// (<see cref="OfAnotherLibrary"/>). It is recorded with the row where its keyword is unknown.
    /// </summary>
    public IMethod Read(MetadataModule module, IMethod resolved, MemberReferenceHandle row)
    {
        var method = OfAnotherLibrary(module, resolved, row) ? new CallSignatureMethod(resolved) : resolved;
        Record(method, [row]);
        return method;
    }

    /// <summary>
    /// The method an answer names for a member of another assembly's class read from
    /// <paramref name="rows"/>, the rows of one name and signature, the first of which the
    /// decompiler's type system resolved to <paramref name="first"/> and the others of which
    /// <paramref name="resolve"/> resolves. It is <paramref name="first"/> where every row was read
    /// from a declaration, and otherwise a method whose keyword is unknown, recorded with the rows
    /// that were not: a row whose method the type system made up, since its class does not declare
    /// it, and a row whose declaration is another library's (<see cref="OfAnotherLibrary"/>). Only
    /// those rows give the reasons, since a row read from a declaration has none. A row that cannot
    /// be resolved names no method anything could be read from, and is passed over.
    /// </summary>
    public IMethod Read(MetadataModule module, IMethod first, IReadOnlyList<MemberReferenceHandle> rows,
        Func<MemberReferenceHandle, IMethod> resolve)
    {
        // Only the keyword of a parameter passed by reference comes from a declaration alone.
        if (!first.Parameters.Any(parameter => ParameterPassing.Of(parameter).ByReference))
            return first;
        var notRead = rows
            .Where((row, index) => (index == 0 ? first : Decoding.OrNull(module, row, () => resolve(row))) is { } method
                && (KeywordIsUnknown(method) || OfAnotherLibrary(module, method, row)))
            .ToList();
        if (notRead.Count == 0)
            return first;
        var named = KeywordIsUnknown(first) ? first : new CallSignatureMethod(first);
        Record(named, notRead);
        return named;
    }

    /// <summary>
    /// The method an answer names for the call that <paramref name="token"/> names in the code of
    /// <paramref name="caller"/>, a method of the assembly of <paramref name="module"/>, the
    /// decompiler's type system: as that type system resolves it, with the caller's type
    /// parameters, and read through <see cref="Read(MetadataModule, IMethod, MemberReferenceHandle)"/>
    /// where the token names a member reference row. Null where the token names no method the type
    /// system can build (<see cref="Decoding"/>).
    /// </summary>
    public IMethod ReadCall(MetadataModule module, MethodDefinitionHandle caller, EntityHandle token)
    {
        var definition = module.GetDefinition(caller);
        var context = new GenericContext(definition.DeclaringTypeDefinition?.TypeParameters, definition.TypeParameters);
        if (Decoding.OrNull(module, token, () => module.ResolveMethod(token, context)) is not { } method)
            return null;
        return RowOf(module.MetadataFile.Metadata, token) is { } row ? Read(module, method, row) : method;
    }

    /// <summary>
    /// The member reference row a call names, itself or as the method of a method specification,
    /// or null where it names a method definition.
    /// </summary>
    public static MemberReferenceHandle? RowOf(MetadataReader metadata, EntityHandle token) =>
        token.Kind switch
        {
            HandleKind.MemberReference => (MemberReferenceHandle)token,
            HandleKind.MethodSpecification
                when metadata.GetMethodSpecification((MethodSpecificationHandle)token).Method is
                    { Kind: HandleKind.MemberReference } method => (MemberReferenceHandle)method,
            _ => null,
        };

    /// <summary>The rows <paramref name="method"/> was read from, or null where none were recorded.</summary>
    public IReadOnlyList<MemberReferenceHandle> Of(IMethod method) =>
        _rows.TryGetValue(method, out var rows) ? rows : null;

    /// <summary>
    /// Record that <paramref name="method"/> was read from <paramref name="rows"/>, where one of
    /// its parameters has a keyword that is unknown; any other method's declaration says all an
    /// answer needs.
    /// </summary>
    private void Record(IMethod method, IReadOnlyList<MemberReferenceHandle> rows)
    {
        if (KeywordIsUnknown(method))
            _rows.AddOrUpdate(method, rows);
    }

    private static bool KeywordIsUnknown(IMethod method) =>
        method.Parameters.Any(parameter => ParameterPassing.Of(parameter).KeywordIsUnknown);

    /// <summary>
    /// True for <paramref name="method"/>, a declaration with a parameter passed by reference that
    /// the type system found for <paramref name="row"/>, where the library the row names does not
    /// yield the method's class: the type system did not find that library and took a class of
    /// the same name from another one (<see cref="UnreadLibrary.OfCalls"/>).
    /// </summary>
    private static bool OfAnotherLibrary(MetadataModule module, IMethod method, MemberReferenceHandle row) =>
        method.Parameters.Any(parameter => ParameterPassing.Of(parameter) is { ByReference: true, KeywordIsUnknown: false })
        && ReferenceFormatter.FullTypeNameOf((method.DeclaringType as ParameterizedType)?.GenericType ?? method.DeclaringType)
            is { } type
        && UnreadLibrary.OfCalls(module.Compilation, module.MetadataFile, type, [row]) is { Unread.Count: > 0 };
}
