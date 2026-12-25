using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Metadata;
using System.Runtime.CompilerServices;
using ICSharpCode.Decompiler.TypeSystem;
using ICSharpCode.Decompiler.TypeSystem.Implementation;

namespace ILens;

/// <summary>
/// Whether a member overrides a member of a base class, and which one.
/// </summary>
/// <remarks>
/// <para>Ask <see cref="Of"/> and <see cref="Overridden"/> for this, never ILSpy's
/// <c>IMember.IsOverride</c>, which reads the flags alone: virtual and no new slot. Since C# 9,
/// on .NET 5 and later, an override may return a more specific type than the member it
/// overrides, <c>override Letter Copy()</c> over <c>virtual Sheet Copy()</c>. The runtime finds
/// the slot an override fills by the whole signature, so the compiler writes such a member as
/// a new slot, with a MethodImpl row that names the member it overrides and with
/// <c>PreserveBaseOverridesAttribute</c>; for a property both sit on the getter. By its flags
/// it is a new virtual member, and a sealed one is no virtual member at all.</para>
/// <para>The attribute tells such a member here, as it does for ILSpy's decompiler, which
/// prints <c>override</c> by it. It is read without the class of the overridden member, which
/// ILens's own type system does not hold when another assembly defines it; whether a MethodImpl
/// row names a class's member or an interface's is not. In 1,579 library files, of the
/// .NET 10 runtime with its desktop part, the .NET Framework, an SDK, a game and its mods,
/// counted on 2026-10-13, the methods that are a new slot with a row naming a class's member
/// and the methods with the attribute are the same 49.</para>
/// <para>The member overridden is the nearest one of the name and parameters up the base
/// classes, which is the one the row names: the declaration that introduced the member or an
/// override of it, whatever that one returns. A member declared anew, <c>new virtual</c>, has
/// such a base member as well and overrides nothing, so whether a member overrides is asked
/// before which.</para>
/// <para>A virtual member without the new-slot flag overrides only where a base class has a
/// virtual member of its name and parameters; the runtime gives it a slot of its own otherwise.
/// The C# and Visual Basic compilers set the flag on every member that introduces a slot, and the
/// F# compiler on none, so by its flags an F# class's abstract member, with a default or without
/// one, reads as an override, and so does an F# struct's implementation of an interface member.
/// The F# compiler's library of the .NET SDK 10.0.404 makes 1,339 calls through such members
/// (counted on 2026-11-14). So in an assembly the F# compiler wrote, which carries
/// FSharpInterfaceDataVersionAttribute, the base member is looked for in a type system that holds
/// every base class: the member's own, or for a member of a module whose host registered one
/// (<see cref="ReadBasesThrough"/>) the decompiler's, since ILens's own holds no class another
/// assembly defines, System.Object included. Where neither holds every base class, the flags
/// decide. A member of an interface overrides nothing, since an interface has no base class; the
/// C# compiler writes an interface's explicit implementation of a base interface's member without
/// the flag as well.</para>
/// <para>The C++/CLI compiler writes the Dispose() it makes of a destructor sealed and without the
/// flag, also where no base class has a Dispose(), so by its flags it reads as a sealed override;
/// the desktop runtime 10.0.15's System.Printing and DirectWriteForwarder hold 23 such classes. An
/// assembly the C++/CLI compiler wrote, which holds a top-level type in one of the namespaces its
/// runtime and its compiler keep their helper types in, &lt;CrtImplementationDetails&gt; and
/// &lt;CppImplementationDetails&gt;, is read as an F# assembly is. Its mixed-mode image does not
/// tell it: an image compiled ahead of time lacks the IL-only flag as well, as every library of
/// the .NET 10 runtime does.</para>
/// <para>Elsewhere the flags decide. The decompiler can read a base class from another version of
/// its library than the assembly was built against, which an allowed folder can hold, or take a
/// class of its name from another library, and a C# override whose base member is missing there
/// would read as a new slot. Outside F#, C++/CLI and interfaces, a build comparison on 2026-12-11
/// over .NET 10.0.15's System.Private.CoreLib and Microsoft.VisualBasic.Core and
/// ICSharpCode.Decompiler found no member whose flags are at odds with the runtime's rule. A
/// compiler found to write such members would argue for reading its assemblies' base classes as
/// well.</para>
/// <para>Library behavior, read in ICSharpCode.Decompiler 11.3.0.10298: <c>IsOverride</c> and
/// <c>IsSealed</c> of a method read its flags alone, and <c>IsVirtual</c> of an instance
/// method holds only with the new-slot flag; <c>InheritanceHelper.GetBaseMembers</c> looks at a
/// base class's accessors only for an accessor, so a method without a property row that
/// overrides one, as the F# compiler writes an object expression's property, finds nothing
/// there. The cases: ReturnOverrideTests and FSharpOverrideTests.</para>
/// </remarks>
public static class Overriding
{
    private const int MaxDepth = 64;

    // ILens's own type system loads no other assembly, so a base class another assembly
    // defines, System.Object included, is an unknown type there or a class without members.
    // Each host registers how a member of its module reads in the decompiler's type system,
    // which holds the assemblies the reference search found; the entry goes with the module
    // when the host is closed.
    private static readonly ConditionalWeakTable<IModule, Counterparts> Registered = new();

    // Whether the F# or the C++/CLI compiler wrote a module's assembly, read once for each module.
    private static readonly ConditionalWeakTable<MetadataModule, StrongBox<bool>> FSharpOrCppCliWritten = new();

    /// <summary>
    /// Lets <see cref="Of"/> read the base classes of a member of <paramref name="module"/>
    /// through <paramref name="counterpartOf"/>, which gives the member as a type system that
    /// holds the assembly's references reads it.
    /// </summary>
    public static void ReadBasesThrough(IModule module, Func<IMember, IMember> counterpartOf) =>
        Registered.AddOrUpdate(module, new Counterparts(counterpartOf));

    /// <summary>True if <paramref name="member"/> overrides a member of a base class.</summary>
    public static bool Of(IMember member) =>
        ReturnsMoreSpecific(member) || (member.IsOverride && !OverridesNothing(member.MemberDefinition));

    /// <summary>
    /// True for a member code calls through a virtual slot: an abstract one, or one virtual by
    /// its flags, whether it introduced the slot or overrides. ILSpy's <c>IsVirtual</c> leaves out
    /// an abstract member and one without the new-slot flag.
    /// </summary>
    public static bool IsVirtual(IMember member) =>
        member.IsVirtual || member.IsAbstract || member.IsOverride || ReturnsMoreSpecific(member);

    /// <summary>
    /// True for a member C# writes as <c>virtual</c>: one that introduces its slot, which a class
    /// below can override. Beside ILSpy's <c>IsVirtual</c>, a member without the new-slot flag
    /// that overrides nothing, unless it is abstract, sealed or a struct's member, which C# writes
    /// without the word. An explicit implementation of an interface's member is never one: C#
    /// writes it without a modifier, and the F# compiler writes it virtual and not sealed, which
    /// ILSpy's <c>IsVirtual</c> reads as virtual.
    /// </summary>
    public static bool IsNewVirtual(IMember member) =>
        !member.IsExplicitInterfaceImplementation
        && !Of(member)
        && (member.IsVirtual
            || (member.IsOverride && !member.IsAbstract && !member.IsSealed
                && member.DeclaringTypeDefinition?.Kind != TypeKind.Struct));

    /// <summary>
    /// The member <paramref name="member"/> overrides, or null: for a member that overrides
    /// nothing, and for an override whose base class the type system does not hold. A walk up the
    /// members it overrides takes <see cref="OverriddenMembers"/>, which ends.
    /// </summary>
    public static IMember Overridden(IMember member) =>
        Of(member) ? BaseMembers(member).FirstOrDefault() : null;

    /// <summary>
    /// The members <paramref name="member"/> overrides, nearest first: <see cref="Overridden"/> of
    /// it, of that one, and on. A cycle of base classes, which only malformed metadata holds,
    /// would make the walk endless, so it ends after 64 members.
    /// </summary>
    public static IEnumerable<IMember> OverriddenMembers(IMember member)
    {
        var current = member;
        for (var depth = 0; depth < MaxDepth && Overridden(current) is { } overridden; depth++)
        {
            yield return overridden;
            current = overridden;
        }
    }

    /// <summary>
    /// The members of the base classes of <paramref name="member"/>'s class that it can
    /// override, nearest first: those of its name and parameters that are virtual by their flags
    /// and neither static nor private, since the runtime looks for the slot a member overrides
    /// among the virtual members alone. A method's are the base classes' methods and accessors,
    /// since the runtime matches a method by its name and signature alone.
    /// </summary>
    /// <remarks>
    /// ILSpy's <c>InheritanceHelper.GetBaseMembers</c> is not asked. It looks at the accessors
    /// of a base class for an accessor alone, and it passes over the member's own class by
    /// comparing objects, while an event builds its class anew at every question in a type
    /// system that keeps no objects, as ILens's own is. There the first base member of an event
    /// is the event itself, on which a walk up the overrides does not end.
    /// Library behavior, read in ICSharpCode.Decompiler 11.3.0.10298: <c>GetBaseMembers</c> and
    /// <c>MetadataEvent.DeclaringTypeDefinition</c> read as described. The case:
    /// AMethodAPropertyAnEventAndAnAccessor_AreAnsweredAlike in OverrideTests.
    /// </remarks>
    private static IEnumerable<IMember> BaseMembers(IMember member)
    {
        var substitution = member.Substitution;
        var own = member.MemberDefinition;
        if (own.DeclaringTypeDefinition is not { } declaring)
            yield break;
        var name = own.Name;
        foreach (var baseType in Decoding.Walked(declaring.GetNonInterfaceBaseTypes()).Reverse())
        {
            if (declaring.Equals(baseType.GetDefinition()))
                continue;
            IEnumerable<IMember> named = own is IMethod
                ? baseType.GetMethods(method => method.Name == name, GetMemberOptions.IgnoreInheritedMembers)
                    .Concat(baseType.GetAccessors(accessor => accessor.Name == name, GetMemberOptions.IgnoreInheritedMembers))
                : baseType.GetMembers(other => other.Name == name && other.SymbolKind == own.SymbolKind,
                    GetMemberOptions.IgnoreInheritedMembers);
            foreach (var candidate in named)
            {
                if (candidate.Accessibility > Accessibility.Private
                    && !candidate.IsStatic
                    && IsVirtual(candidate)
                    && !candidate.MemberDefinition.Equals(own)
                    && SameParameters(own, candidate))
                    yield return candidate.Specialize(substitution);
            }
        }
    }

    /// <summary>
    /// True where <paramref name="method"/> keeps code that names it from reaching
    /// <paramref name="inherited"/>, a method of a base type of its class: it overrides that one or
    /// hides it, having its name and its parameters as the class sees the base type, whose type
    /// parameters it gives.
    /// </summary>
    public static bool HidesOrOverrides(IMethod method, IMethod inherited) =>
        method.Name == inherited.Name
        && method.DeclaringTypeDefinition is { } declaring
        && Decoding.Walked(declaring.GetAllBaseTypes()).Any(baseType =>
            !declaring.Equals(baseType.GetDefinition())
            && baseType.GetDefinition()?.Equals(inherited.DeclaringTypeDefinition) == true
            && SameParameters(method, inherited.MemberDefinition.Specialize(baseType.GetSubstitution())));

    /// <summary>
    /// True for two members of one name that take the same parameters, a method and an accessor
    /// alike. ILSpy's <c>SignatureComparer</c> tells a method from an accessor by its kind.
    /// </summary>
    private static bool SameParameters(IMember own, IMember candidate) => (own, candidate) switch
    {
        (IMethod method, IMethod other) => method.TypeParameters.Count == other.TypeParameters.Count
            && ParameterListComparer.Instance.Equals(method.Parameters, other.Parameters),
        _ => SignatureComparer.Ordinal.Equals(own, candidate),
    };

    /// <summary>
    /// True for <paramref name="definition"/>, a member without the new-slot flag, that overrides
    /// nothing where ILens reads the runtime's rule (see the remarks): a member of an interface,
    /// and a member of an assembly the F# or the C++/CLI compiler wrote where no base class has a
    /// member it can override, read in a type system that holds every base class.
    /// </summary>
    private static bool OverridesNothing(IMember definition) =>
        definition.DeclaringTypeDefinition is { Kind: TypeKind.Interface }
        || (definition.ParentModule is MetadataModule module && WrittenByFSharpOrCppCli(module)
            && (Registered.TryGetValue(module, out var counterparts)
                ? counterparts.OverridesNothing(definition)
                : ReadsNoBaseMember(definition) ?? false));

    /// <summary>
    /// True for a module of an assembly the F# compiler wrote, which carries
    /// FSharpInterfaceDataVersionAttribute, or the C++/CLI compiler, which holds a top-level
    /// namespace &lt;CrtImplementationDetails&gt; or &lt;CppImplementationDetails&gt;.
    /// </summary>
    private static bool WrittenByFSharpOrCppCli(MetadataModule module) =>
        FSharpOrCppCliWritten.GetValue(module, static read =>
        {
            var metadata = read.MetadataFile.Metadata;
            return new(AssemblyHost.CarriesAssemblyAttribute(metadata, "Microsoft.FSharp.Core.FSharpInterfaceDataVersionAttribute")
                || metadata.GetNamespaceDefinitionRoot().NamespaceDefinitions.Any(handle =>
                    metadata.StringComparer.Equals(metadata.GetNamespaceDefinition(handle).Name, "<CrtImplementationDetails>")
                    || metadata.StringComparer.Equals(metadata.GetNamespaceDefinition(handle).Name, "<CppImplementationDetails>")));
        }).Value;

    /// <summary>
    /// True where the type system of <paramref name="definition"/> holds every base class of its
    /// class and none has a member it can override, false where one has, and null where a base
    /// class is not held and none of those held has one.
    /// </summary>
    private static bool? ReadsNoBaseMember(IMember definition) =>
        BaseMembers(definition).Any() ? false
        : HoldsEveryBaseClass(definition.DeclaringTypeDefinition) ? true
        : null;

    /// <summary>
    /// True where every base class of <paramref name="type"/>, System.Object included, is a class
    /// its type system read from an assembly: neither an unknown type, which stands for a class
    /// of an assembly it does not hold, nor a stand-in of the minimal core library, which has no
    /// members. An interface has none.
    /// </summary>
    private static bool HoldsEveryBaseClass(ITypeDefinition type)
    {
        IType current = type;
        for (var depth = 0; depth < MaxDepth; depth++)
        {
            if (current.GetDefinition() is not { ParentModule: MetadataModule } definition)
                return false;
            if (definition.KnownTypeCode == KnownTypeCode.Object
                || TypeWalker.BaseClassOf(definition) is not { } baseClass)
                return true;
            current = baseClass;
        }
        return false;
    }

    /// <summary>
    /// The registered reading of a host's module: a member that the module's own type system
    /// cannot settle is read again as the decompiler's type system holds it, once for each
    /// member, since the answer does not change while the host lives.
    /// </summary>
    private sealed class Counterparts(Func<IMember, IMember> counterpartOf)
    {
        private readonly ConcurrentDictionary<EntityHandle, bool> _overridesNothing = new();

        public bool OverridesNothing(IMember definition)
        {
            if (definition.MetadataToken.IsNil)
                return ReadsNoBaseMember(definition) ?? false;
            return _overridesNothing.GetOrAdd(definition.MetadataToken, _ =>
                ReadsNoBaseMember(definition)
                ?? (counterpartOf(definition) is { } counterpart ? ReadsNoBaseMember(counterpart) : null)
                ?? false);
        }
    }

    /// <summary>
    /// True for an override that no class can override again. ILSpy's <c>IsSealed</c> does not
    /// say so for a new slot.
    /// </summary>
    public static bool IsSealed(IMember member) =>
        member.IsSealed || (ReturnsMoreSpecific(member) && IsFinal(MarkedMethod(member)));

    /// <summary>
    /// True for an override with another return type than the member it overrides has, which
    /// its flags do not show as an override.
    /// </summary>
    private static bool ReturnsMoreSpecific(IMember member) =>
        MarkedMethod(member)?.HasAttribute(KnownAttribute.PreserveBaseOverrides) == true;

    /// <summary>The method that carries the compiler's mark: the method itself, or a property's getter.</summary>
    private static IMethod MarkedMethod(IMember member) => member.MemberDefinition switch
    {
        IMethod method => method,
        IProperty property => property.Getter,
        _ => null,
    };

    private static bool IsFinal(IMethod method) =>
        method is { ParentModule: MetadataModule module, MetadataToken: { IsNil: false, Kind: HandleKind.MethodDefinition } token }
        && (module.MetadataFile.Metadata.GetMethodDefinition((MethodDefinitionHandle)token).Attributes
            & MethodAttributes.Final) != 0;
}
