using System.Reflection.Metadata;
using System.Runtime.CompilerServices;
using ICSharpCode.Decompiler.TypeSystem;
using ICSharpCode.Decompiler.TypeSystem.Implementation;

namespace ILens;

/// <summary>
/// Type-system traversal helpers. Centralized so the inheritance-walk boundary
/// (stop below <c>System.Object</c>; the base class chain, or an interface's base interfaces)
/// lives in one place.
/// </summary>
public static class TypeWalker
{
    /// <summary>
    /// How deep a base class chain may run before it is taken for a cycle in malformed
    /// metadata. Real hierarchies stay far below it.
    /// </summary>
    private const int MaxDepth = 64;

    /// <summary>
    /// The methods the file holds for <paramref name="type"/>. ILSpy's <c>Methods</c> adds a
    /// parameterless constructor to every struct and enum that declares none, since C# allows
    /// <c>new T()</c> on one; it has no metadata row, so the decompiler and the analyzers fail
    /// on it, and the compiler emits no call to it. Every reader of a type's methods takes
    /// them from here, so that no list shows a constructor no question can be answered about.
    /// </summary>
    public static IEnumerable<IMethod> DeclaredMethods(this ITypeDefinition type) =>
        type.Methods.Where(method => !method.MetadataToken.IsNil);

    /// <summary>
    /// Walk the base class chain of <paramref name="type"/> that its own assembly defines,
    /// excluding interfaces and <c>System.Object</c>, or for an interface the base interfaces its
    /// own assembly defines. Yields each base type once: base classes closest-first, and base
    /// interfaces each before its own, as <see cref="WalkConstructedBaseInterfaces"/> orders them.
    /// </summary>
    public static IEnumerable<ITypeDefinition> WalkBaseTypes(ITypeDefinition type) =>
        WalkConstructedBaseTypes(type).Select(baseType => baseType.GetDefinition()!).Distinct();

    /// <summary>
    /// The chain <see cref="WalkBaseTypes"/> yields, each base type as <paramref name="type"/>
    /// sees it: a generic base comes with the type arguments the chain gives it, so its
    /// <see cref="IType.GetSubstitution"/> turns a member's signature into the one the member
    /// has on <paramref name="type"/>. For an interface, the base interfaces its own assembly
    /// defines, as <see cref="WalkConstructedBaseInterfaces"/> orders them.
    /// </summary>
    /// <remarks>
    /// The walk stops at the first base class another assembly defines. ILens's type system
    /// holds only the inspected assembly and a minimal core library, so such a class is an
    /// unknown type there, or, for a core type such as <c>System.Exception</c>, a definition
    /// without members. <see cref="WalkExternalBaseTypes"/> goes on from there in a type system
    /// that holds the assembly's references.
    /// </remarks>
    public static IEnumerable<IType> WalkConstructedBaseTypes(ITypeDefinition type)
    {
        if (type.Kind == TypeKind.Interface)
            return WalkConstructedBaseInterfaces(type).Read
                .Where(baseType => baseType.GetDefinition()!.ParentModule == type.ParentModule);
        return WalkBaseClasses(type);
    }

    private static IEnumerable<IType> WalkBaseClasses(ITypeDefinition type)
    {
        IType current = type;
        for (var depth = 0; depth < MaxDepth; depth++)
        {
            var baseType = BaseClassOf(current);
            if (baseType?.GetDefinition() is not { } definition
                || IsObject(definition)
                || definition.ParentModule != type.ParentModule)
                yield break;

            yield return baseType;
            current = baseType;
        }
    }

    /// <summary>
    /// The base classes of <paramref name="counterpart"/> that another assembly defines, read in
    /// the type system <paramref name="counterpart"/> belongs to, closest first and each as
    /// <paramref name="counterpart"/> sees it, up to but excluding <c>System.Object</c>. A base
    /// class that type system cannot read either ends the walk and is returned as
    /// <see cref="ExternalBases.Unread"/>: an unknown type, one of an assembly the resolver could
    /// not load or that the assembly it loaded does not hold, or a definition from the minimal
    /// core library, which the type system falls back to when it finds no core library. For an
    /// interface, the base interfaces another assembly defines, as
    /// <see cref="WalkConstructedBaseInterfaces"/> orders them, and those it could not read as
    /// one (<see cref="UnreadBase.Join"/>).
    /// </summary>
    /// <param name="counterpart">The type as a type system holding the assembly's references
    /// sees it, such as the decompiler's.</param>
    public static ExternalBases WalkExternalBaseTypes(ITypeDefinition counterpart)
    {
        if (counterpart.Kind == TypeKind.Interface)
        {
            var (read, unread) = WalkConstructedBaseInterfaces(counterpart);
            return new ExternalBases(
                [.. read.Where(baseType => baseType.GetDefinition()!.ParentModule != counterpart.ParentModule)],
                UnreadBase.Join(unread));
        }

        var levels = new List<IType>();
        IType current = counterpart;
        for (var depth = 0; depth < MaxDepth; depth++)
        {
            var baseType = BaseClassOf(current);
            if (baseType is null)
                break;

            var definition = baseType.GetDefinition();
            if (definition is not null && IsObject(definition))
                break;
            if (definition is not null && definition.ParentModule == counterpart.ParentModule)
            {
                // The assembly's own, which WalkConstructedBaseTypes yields.
                current = baseType;
                continue;
            }
            if (definition?.ParentModule is not MetadataModule)
                return new ExternalBases(levels, UnreadBase.Of(current, baseType));

            levels.Add(baseType);
            current = baseType;
        }
        return new ExternalBases(levels, null);
    }

    /// <summary>
    /// Whether <paramref name="counterpart"/> is <c>System.Attribute</c> or derives from it, read
    /// in the type system <paramref name="counterpart"/> belongs to. A base class that type
    /// system does not hold ends the walk without an answer and is returned as <c>Unread</c>,
    /// with <c>Derives</c> false. A class of the minimal core library, which ends
    /// <see cref="WalkExternalBaseTypes"/>, does not end this walk: it has no members, but it
    /// names its base class.
    /// </summary>
    /// <param name="counterpart">The type as a type system holding the assembly's references
    /// sees it, such as the decompiler's.</param>
    public static (bool Derives, UnreadBase Unread) DerivesFromAttribute(ITypeDefinition counterpart)
    {
        IType derived = counterpart;
        IType current = counterpart;
        for (var depth = 0; depth < MaxDepth; depth++)
        {
            // By name, so a reference to System.Attribute counts where its assembly is not held.
            if (current.ReflectionName == "System.Attribute")
                return (true, null);
            if (current.GetDefinition() is null)
                return (false, UnreadBase.Of(derived, current));

            var baseType = BaseClassOf(current);
            if (baseType is null)
                break;
            derived = current;
            current = baseType;
        }
        return (false, null);
    }

    /// <summary>
    /// The base types of <paramref name="counterpart"/>, classes and interfaces alike, that the
    /// type system it belongs to cannot read, each the nearest on its path: an unknown type, one
    /// of an assembly the resolver could not load or that the assembly it loaded does not hold,
    /// or a definition from the minimal core library. What such a type derives from or
    /// implements is not known either.
    /// <c>System.Object</c> is left out, since it has no base type and implements nothing.
    /// </summary>
    /// <param name="counterpart">The type as a type system holding the assembly's references
    /// sees it, such as the decompiler's.</param>
    /// <param name="seen">The reflection names of the base types earlier walks met, which this
    /// one passes over and adds to, so that the walks of one question read each type once; a
    /// type an earlier walk found unread was returned by that walk.</param>
    public static IReadOnlyList<UnreadBase> UnreadBaseTypes(ITypeDefinition counterpart, ISet<string> seen = null)
    {
        var unread = new List<UnreadBase>();
        seen ??= new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<IType>();
        pending.Enqueue(counterpart);
        while (pending.TryDequeue(out var current))
        {
            foreach (var baseType in DirectBases(current))
            {
                if (!seen.Add(baseType.ReflectionName))
                    continue;

                var definition = baseType.GetDefinition();
                if (definition?.ParentModule is MetadataModule)
                    pending.Enqueue(baseType);
                else if (definition is null || !IsObject(definition))
                    unread.Add(UnreadBase.Of(current, baseType));
            }
        }
        return unread;
    }

    /// <summary>
    /// The base interfaces of <paramref name="type"/>, an interface, read in the type system it
    /// belongs to, each once and each before the base interfaces it has itself: the interfaces it
    /// lists, and theirs in turn. C# looks a name up among their members as among the
    /// interface's own. A base interface that type system cannot read is among the unread ones
    /// instead, as <see cref="UnreadBaseTypes"/> gives it. None for a type that is no interface.
    /// </summary>
    public static (IReadOnlyList<ITypeDefinition> Read, IReadOnlyList<UnreadBase> Unread) WalkBaseInterfaces(
        ITypeDefinition type)
    {
        var (read, unread) = WalkConstructedBaseInterfaces(type);
        return ([.. read.Select(baseType => baseType.GetDefinition()!).Distinct()], unread);
    }

    /// <summary>
    /// The base interfaces <see cref="WalkBaseInterfaces"/> gives, each as
    /// <paramref name="type"/> sees it, with the type arguments the interfaces it lists give it.
    /// </summary>
    /// <remarks>
    /// Metadata lists every base interface an interface has, its base interfaces' own among them,
    /// so the order of a walk can put an interface after one of its base interfaces, where the
    /// nearest level that declares a name would then be the base interface's. An interface has
    /// more base interfaces than each of its own has, at least that one more, so the count, most
    /// first, puts each before its base interfaces; the walk's order keeps the rest.
    /// </remarks>
    public static (IReadOnlyList<IType> Read, IReadOnlyList<UnreadBase> Unread) WalkConstructedBaseInterfaces(
        IType type)
    {
        var read = new List<IType>();
        var unread = new List<UnreadBase>();
        if (type.Kind != TypeKind.Interface)
            return (read, unread);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<IType>();
        pending.Enqueue(type);
        while (pending.TryDequeue(out var current))
        {
            foreach (var baseType in DirectBases(current))
            {
                if (!seen.Add(baseType.ReflectionName))
                    continue;

                var definition = baseType.GetDefinition();
                if (definition?.ParentModule is MetadataModule)
                {
                    if (definition.Kind != TypeKind.Interface)
                        continue;
                    read.Add(baseType);
                    pending.Enqueue(baseType);
                }
                else if (definition is null || !IsObject(definition))
                    unread.Add(UnreadBase.Of(current, baseType));
            }
        }
        var ordered = read
            .Select((baseType, order) => (baseType, order, Bases: CountBaseInterfaces(baseType)))
            .OrderByDescending(entry => entry.Bases)
            .ThenBy(entry => entry.order)
            .Select(entry => entry.baseType)
            .ToList();
        return (ordered, unread);
    }

    /// <summary>
    /// How many base interfaces <paramref name="type"/> has, read or not, each counted once.
    /// </summary>
    private static int CountBaseInterfaces(IType type)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<IType>();
        pending.Enqueue(type);
        while (pending.TryDequeue(out var current))
        {
            foreach (var baseType in DirectBases(current))
            {
                if (baseType.Kind == TypeKind.Interface || baseType.GetDefinition() is null)
                {
                    if (seen.Add(baseType.ReflectionName))
                        pending.Enqueue(baseType);
                }
            }
        }
        return seen.Count;
    }

    /// <summary>
    /// Where a name set in an attribute, as <c>Text</c> in <c>[Label(Text = "x")]</c>, leads from
    /// <paramref name="attributeClass"/>, read in the type system that class belongs to. C#
    /// takes the first class, from the attribute's own upward, that declares a public field or
    /// property of the name. One that is not public is out of reach where the attribute is
    /// written and hides nothing there. A property that overrides is passed over, since C#
    /// binds a name to the declaration that introduced it.
    /// </summary>
    /// <param name="stopAt">
    /// True for a class the walk ends at whatever it declares: one the caller asks about and
    /// knows by name alone, so that the name is taken as the caller named it on that class.
    /// </param>
    /// <returns>
    /// The member found, or that the walk ended at such a class, or the class it could not
    /// read, an unknown type of an assembly the resolver could not load or that the assembly
    /// it loaded does not hold, with the class below it on the walk, null when that is the
    /// attribute's class itself. Nothing when no class up to <c>System.Object</c> declares the
    /// name.
    /// </returns>
    public static (IMember Declared, bool Stopped, IType Unread, IType BelowUnread) FindSetByName(
        IType attributeClass, string name, Func<IType, bool> stopAt)
    {
        IType below = null;
        var current = attributeClass;
        for (var depth = 0; depth < MaxDepth; depth++)
        {
            if (stopAt(current))
                return (null, true, null, null);

            var definition = current.GetDefinition();
            if (definition is null)
                return (null, false, current, below);
            // A class of the minimal core library has no members to read. The only ones an
            // attribute class derives from are System.Attribute and System.Object, which
            // declare nothing an attribute can set.
            if (definition.ParentModule is MetadataModule)
            {
                var declared = (IMember)definition.Fields.FirstOrDefault(field =>
                        field.Name == name && field.Accessibility == Accessibility.Public)
                    ?? definition.Properties.FirstOrDefault(property =>
                        property.Name == name && property.Accessibility == Accessibility.Public && !Overriding.Of(property));
                if (declared is not null)
                    return (declared, false, null, null);
            }

            var baseType = BaseClassOf(current);
            if (baseType is null)
                break;
            below = current;
            current = baseType;
        }
        return default;
    }

    /// <summary>
    /// The class <paramref name="type"/> derives from, or null for an interface and for a type
    /// without one. A type's direct base types name its base class first and its interfaces
    /// after it, so the first is taken: an unknown type, which stands for a class of an assembly
    /// the type system does not hold, carries nothing else that marks it as a class.
    /// </summary>
    internal static IType BaseClassOf(IType type)
    {
        if (type.Kind == TypeKind.Interface)
            return null;
        var first = DirectBases(type).FirstOrDefault();
        return first?.Kind == TypeKind.Interface ? null : first;
    }

    /// <summary>
    /// The direct base types of <paramref name="type"/>, as ILSpy's <c>DirectBaseTypes</c> reads
    /// them, or an error that names the class where they cannot be decoded
    /// (<see cref="Decoding.Failed"/>), since the type system's own error names none.
    /// ILens's own reads of a type's direct base types go through here.
    /// </summary>
    /// <remarks>
    /// Library behavior, read in ICSharpCode.Decompiler 11.3.0.10298: <c>DirectBaseTypes</c> reads
    /// a base class the metadata reader cannot read as unknown, and so does it where building the
    /// base type throws ArgumentOutOfRangeException or IndexOutOfRangeException, but it reads a
    /// base class whose signature names an array of rank 0 with the rank clamped to 1, and passes
    /// on the ArgumentException of a count of type arguments that does not match the generic type.
    /// The class's row is therefore read for such an array (<see cref="Decoding.DirectBases"/>),
    /// and ILSpy's own walks, such as GetAllBaseTypes, are read through
    /// <see cref="Decoding.Walked"/>. The cases: UndecodableBaseTests.
    /// </remarks>
    public static IReadOnlyList<IType> DirectBases(IType type)
    {
        try
        {
            return Decoding.DirectBases(type);
        }
        catch (Exception e) when (Decoding.Failed(e))
        {
            throw new ArgumentException(
                $"The base types of {ReferenceFormatter.FormatTypeName(type)} cannot be decoded.", e);
        }
    }

    /// <summary>
    /// The class among <paramref name="type"/> and its base types whose own base types cannot be
    /// decoded (<see cref="DirectBases"/>), or null where every base type can be read.
    /// </summary>
    public static ITypeDefinition UndecodableBase(IType type)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<IType>();
        pending.Enqueue(type);
        while (pending.TryDequeue(out var current))
        {
            IEnumerable<IType> bases;
            try
            {
                bases = Decoding.DirectBases(current);
            }
            catch (Exception e) when (Decoding.Failed(e))
            {
                return current.GetDefinition();
            }
            foreach (var baseType in bases)
            {
                if (seen.Add(baseType.ReflectionName))
                    pending.Enqueue(baseType);
            }
        }
        return null;
    }

    private static readonly ConditionalWeakTable<IModule, IReadOnlyDictionary<TypeDefinitionHandle, ITypeDefinition>>
        UndecodableByModule = new();

    /// <summary>
    /// The types of <paramref name="module"/> whose base types cannot all be read, each with the
    /// class among them whose own base types cannot be decoded (<see cref="UndecodableBase"/>):
    /// that class and the classes derived from it. A walk over every class of an assembly passes
    /// them over, since ILSpy's walks over base types fail on them, and its answer names the
    /// classes it passed over (<see cref="UnreadBase.Undecodable"/>). Read once for each module.
    /// </summary>
    public static IReadOnlyDictionary<TypeDefinitionHandle, ITypeDefinition> UndecodableIn(IModule module) =>
        UndecodableByModule.GetValue(module, read => read.TypeDefinitions
            .Select(type => (Type: type, Cause: UndecodableBase(type)))
            .Where(entry => entry.Cause is not null)
            .ToDictionary(entry => (TypeDefinitionHandle)entry.Type.MetadataToken, entry => entry.Cause));

    /// <summary>
    /// Whether a walk over every class of <paramref name="type"/>'s assembly passes the type over
    /// (<see cref="UndecodableIn"/>), and if so, the class it notes in its answer.
    /// </summary>
    public static bool PassedOver(ITypeDefinition type, out ITypeDefinition cause) =>
        UndecodableIn(type.ParentModule).TryGetValue((TypeDefinitionHandle)type.MetadataToken, out cause);

    private static bool IsObject(ITypeDefinition type) => type.FullName == "System.Object";

    /// <summary>
    /// Whether <paramref name="method"/> extends a type: an extension method, a static method
    /// with ExtensionAttribute, or a method the compiler made of a member of a C# 14 extension
    /// block that carries no such attribute, a property's accessor or a static member
    /// (<see cref="BlockMemberOf"/>).
    /// </summary>
    public static bool IsExtension(IMethod method) =>
        method.IsExtensionMethod || BlockMemberOf(method) is not null;

    /// <summary>
    /// The member of a C# 14 extension block the compiler made <paramref name="method"/> of,
    /// where the method carries no ExtensionAttribute: the accessor of a block's property, or a
    /// block's static member. Null for any other method, an instance method of a block included,
    /// which carries the attribute and is an extension method of the classic form.
    /// </summary>
    /// <remarks>
    /// The C# 14 compiler puts ExtensionAttribute on the method it makes of a block's instance
    /// method alone; the method it makes of an instance property's accessor takes the receiver as
    /// its first parameter as well, and that of a static member takes none, whose receiver only the
    /// block's marker method names.
    /// Library behavior, read in ICSharpCode.Decompiler 11.3.0.10298: ExtensionInfo, which a type
    /// system built with ExtensionMembers gives a class that declares blocks, maps a method of the
    /// class to the block member it was made of (InfoOfImplementationMember), looked up by the
    /// method's MemberDefinition. The case: ExtensionBlockTests, through InterfaceShapes'
    /// GaugeExtensions.
    /// </remarks>
    public static ExtensionMemberInfo? BlockMemberOf(IMethod method) =>
        method.IsStatic && !method.IsExtensionMethod
        && method.DeclaringTypeDefinition is { IsStatic: true, DeclaringTypeDefinition: null } container
        && container.ExtensionInfo is { } extensions
            ? extensions.InfoOfImplementationMember((IMethod)method.MemberDefinition)
            : null;

    /// <summary>
    /// The type an extension method extends: its first parameter's type, without the reference a
    /// receiver passed by <c>ref</c>, <c>in</c> or <c>ref readonly</c> is, and for the method the
    /// compiler made of a C# 14 extension block's static member, which takes no receiver, the
    /// block's receiver, with the block's type parameters read as the method's own, which the
    /// compiler gives the method first. ILSpy reads <c>System.IntPtr</c> and
    /// <c>System.UIntPtr</c> in a signature as <c>nint</c> and <c>nuint</c>, special types
    /// without a definition, which C# takes for the same types, so those come back as the types
    /// they name.
    /// </summary>
    public static IType ExtendedType(IMethod extensionMethod)
    {
        var type = BlockMemberOf(extensionMethod) is { ExtensionMember.IsStatic: true } member
            ? BlockReceiver(member, extensionMethod)
            : extensionMethod.Parameters[0].Type;
        while (type is ModifiedType modified)
            type = modified.ElementType;
        if (type is ByReferenceType reference)
            type = reference.ElementType;
        return type.Kind switch
        {
            TypeKind.NInt => extensionMethod.Compilation.FindType(KnownTypeCode.IntPtr),
            TypeKind.NUInt => extensionMethod.Compilation.FindType(KnownTypeCode.UIntPtr),
            _ => type,
        };
    }

    /// <summary>
    /// The receiver of the block <paramref name="member"/> belongs to, the parameter of its marker
    /// method, read for <paramref name="method"/>, the method the compiler made of a static member
    /// of the block: the block's type parameters, which the grouping class declares, become the
    /// method's first ones.
    /// </summary>
    private static IType BlockReceiver(ExtensionMemberInfo member, IMethod method)
    {
        var receiver = member.ExtensionMarkerMethod.Parameters[0].Type;
        var count = member.ExtensionGroupingTypeParameters.Count;
        return count == 0 || method.TypeParameters.Count < count
            ? receiver
            : receiver.AcceptVisitor(new TypeParameterSubstitution(
                method.TypeParameters.Take(count).Cast<IType>().ToList(), null));
    }

    /// <summary>
    /// The types under which <c>analyze</c> with <c>extension_methods</c> lists
    /// <paramref name="extensionMethod"/>: the type it extends (<see cref="ExtendedType"/>), or
    /// for a receiver that is a type parameter each type its constraints name, as if that type
    /// were the receiver, and for one whose constraints name no type <c>System.ValueType</c>
    /// where it has struct or unmanaged and <c>System.Object</c> otherwise, the types a receiver
    /// of that kind would name.
    /// </summary>
    public static IEnumerable<IType> ListedUnder(IMethod extensionMethod)
    {
        var extended = ExtendedType(extensionMethod);
        if (extended is not ITypeParameter parameter)
            return [extended];
        var named = WrittenConstraints(parameter).Where(type => type.Kind != TypeKind.TypeParameter).ToList();
        if (named.Count > 0)
            return named;
        return [extensionMethod.Compilation.FindType(
            parameter.HasValueTypeConstraint ? KnownTypeCode.ValueType : KnownTypeCode.Object)];
    }

    /// <summary>
    /// The method the compiler made of <paramref name="declared"/>, a method or an accessor of a
    /// C# 14 extension block's member, which every answer names in its place; null where
    /// <paramref name="declared"/> is null or <paramref name="extensions"/> maps it to none.
    /// </summary>
    /// <remarks>
    /// Library behavior, read in ICSharpCode.Decompiler 11.3.0.10298: GetMembersOfGroup gives a
    /// block's members specialized to the block's own type parameters, while
    /// InfoOfExtensionMember looks a member up by the definition the compiler's grouping class
    /// holds, so it is given the member's MemberDefinition. The case:
    /// ListMembers_ListsABlocksMembersUnderTheBlock in ExtensionBlockTests, whose block with a
    /// type parameter lists First.
    /// </remarks>
    public static IMethod ImplementationOf(ExtensionInfo extensions, IMethod declared) =>
        declared is null
            ? null
            : extensions?.InfoOfExtensionMember((IMethod)declared.MemberDefinition)?.ImplementationMethod;

    /// <summary>
    /// The type constraints of <paramref name="parameter"/> as C# writes them in its where
    /// clause, in their order: <c>System.Object</c> and <c>System.ValueType</c> left out, which a
    /// constraint names only for struct or unmanaged, written there as that word.
    /// </summary>
    /// <remarks>
    /// Compared by name, since ILens's own type system can know the core library's types by
    /// name alone.
    /// </remarks>
    public static IEnumerable<IType> WrittenConstraints(ITypeParameter parameter) =>
        parameter.TypeConstraints.Select(constraint => constraint.Type)
            .Where(type => ReferenceFormatter.FullTypeNameOf(type)?.ReflectionName is not ("System.Object" or "System.ValueType"));

    /// <summary>
    /// True for a type parameter every type meets: one without class, struct, unmanaged, new()
    /// or a type constraint. A notnull constraint is left aside, since C# only warns where it is
    /// not met.
    /// </summary>
    public static bool ConstrainsNothing(ITypeParameter parameter) =>
        !parameter.HasReferenceTypeConstraint && !parameter.HasValueTypeConstraint
        && !parameter.HasDefaultConstructorConstraint && !WrittenConstraints(parameter).Any();

    /// <summary>
    /// The type parameters <paramref name="type"/> declares itself: ILSpy gives a nested type
    /// those of the types enclosing it as well, first.
    /// </summary>
    public static IEnumerable<ITypeParameter> OwnTypeParameters(ITypeDefinition type) =>
        type.TypeParameters.Skip(type.DeclaringTypeDefinition?.TypeParameterCount ?? 0);

    /// <summary>
    /// True for a type that names a type parameter: one itself, or an array, a pointer, a
    /// reference, a construction or a tuple with one in it.
    /// </summary>
    public static bool NamesTypeParameter(IType type) => type switch
    {
        ITypeParameter => true,
        TypeWithElementType withElement => NamesTypeParameter(withElement.ElementType),
        ParameterizedType constructed => constructed.TypeArguments.Any(NamesTypeParameter),
        TupleType tuple => tuple.ElementTypes.Any(NamesTypeParameter),
        _ => false,
    };
}

/// <summary>
/// The base classes of a type that another assembly defines, closest first, or for an interface
/// its base interfaces another assembly defines, each before its own, as a type system holding
/// the assembly's references reads them, and the base class that walk could not read, where it
/// stops, or for an interface every base interface it could not read, as one; null where it read
/// every one.
/// </summary>
public sealed record ExternalBases(IReadOnlyList<IType> Levels, UnreadBase Unread)
{
    public static readonly ExternalBases None = new([], null);
}

/// <summary>
/// A base class no type system ILens holds could read: its name, and the libraries the
/// references to it name, each as the reference search left it (<see cref="UnreadLibrary"/>),
/// none when the references name no assembly. For an interface it can stand for several base
/// interfaces (<see cref="Join"/>).
/// </summary>
public sealed record UnreadBase(string TypeName, IReadOnlyList<UnreadLibrary> Libraries)
{
    /// <summary>The base types this one stands for where <see cref="Join"/> made it of several, and null for one.</summary>
    private IReadOnlyList<UnreadBase> Several { get; init; }

    /// <summary>Why the class was not read, as a message says it.</summary>
    public string Reason => UnreadLibrary.Reason(Several?.Select(part => (part.TypeName, part.Libraries)) ?? [(TypeName, Libraries)]);

    /// <summary>
    /// What an answer did not search, as its line names it: <c>Lib.Widget and its base types</c>,
    /// or <c>Lib.IFront, Lib.IBack and their base types</c> where this stands for several.
    /// </summary>
    public string AndBaseTypes => $"{TypeName} and {(Several is null ? "its" : "their")} base types";

    /// <summary><see cref="AndBaseTypes"/> for a line that asks whether one of them has a member.</summary>
    public string OrBaseTypes => $"{TypeName} or {(Several is null ? "its" : "their")} base types";

    /// <summary>
    /// <paramref name="unread"/>, the base interfaces of an interface that the type system it
    /// belongs to could not read, as one: null for none, the one for one, and for several one
    /// whose name lists them and whose reason gives each the libraries its references name.
    /// </summary>
    internal static UnreadBase Join(IReadOnlyList<UnreadBase> unread) => unread.Count switch
    {
        0 => null,
        1 => unread[0],
        _ => new UnreadBase(string.Join(", ", unread.Select(part => part.TypeName)),
            [.. unread.SelectMany(part => part.Libraries).Distinct()]) { Several = unread },
    };

    /// <summary>
    /// <paramref name="baseType"/>, the base class of <paramref name="derived"/>, with the
    /// libraries that <paramref name="derived"/>'s own assembly names for it, as the type
    /// system <paramref name="derived"/> belongs to holds them.
    /// </summary>
    internal static UnreadBase Of(IType derived, IType baseType)
    {
        IReadOnlyList<UnreadLibrary> libraries = baseType.GetDefinitionOrUnknown() is { } named
            && derived.GetDefinition()?.ParentModule is MetadataModule module
            ? UnreadLibrary.Of(module.Compilation, module.MetadataFile, named.FullTypeName)
            : [];
        return new UnreadBase(ReferenceFormatter.FormatTypeName(baseType), libraries);
    }

    /// <summary>
    /// <paramref name="type"/>, a class of the assembly whose base types cannot be decoded
    /// (<see cref="TypeWalker.UndecodableBase"/>), as a walk that passed it over names it.
    /// </summary>
    internal static UnreadBase Undecodable(ITypeDefinition type) =>
        new(ReferenceFormatter.FormatTypeName(type), [UnreadLibrary.Undecodable]);

    /// <summary>
    /// The line an answer ends with for the classes a walk over every class of the assembly
    /// passed over (<see cref="TypeWalker.UndecodableIn"/>), each with the classes derived from
    /// it; null for none.
    /// </summary>
    internal static string PassedOverLine(IReadOnlyList<UnreadBase> passedOver) => passedOver.Count == 0
        ? null
        : $"Not checked: {string.Join(", ", passedOver.Select(unread => unread.TypeName))} and the classes derived from " +
            $"{(passedOver.Count == 1 ? "it" : "them")}; " +
            UnreadLibrary.Reason(passedOver.Select(unread => (unread.TypeName, unread.Libraries)));
}
