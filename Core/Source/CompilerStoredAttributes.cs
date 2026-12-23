using System.Reflection;
using System.Reflection.Metadata;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.TypeSystem;

namespace ILens;

/// <summary>
/// The attributes a compiler writes no attribute row for: those it keeps as flags or in table
/// rows of their own, such as <c>[Serializable]</c>, <c>[StructLayout]</c> and
/// <c>[DllImport]</c>, those it keeps in the assembly's own row, such as
/// <c>[assembly: AssemblyVersion]</c>, a type forward, and the security attributes, which it
/// keeps as declarative security. No reference row names such an attribute's class, so the
/// assembly shows its use here alone. Nor does a row name an enum such an attribute takes a
/// value of, such as <c>UnmanagedType</c>.
/// </summary>
/// <remarks>
/// <para>
/// Library behavior, read in ICSharpCode.Decompiler 11.3.0.10298: the type system builds these
/// attributes from the flags and rows, and its rules for which flags make which attribute are
/// taken over, so that an answer agrees with the attributes decompiled code shows, but for
/// the shapes the next paragraph names. Where the flags are those a declaration has without the
/// attribute, it builds none. Its <c>HasAttribute</c> knows such an attribute only by the
/// definition of its class, which the core library ILens loads does not hold, so the attribute is
/// known here by its class's name.
/// ILSpyX's <c>AttributeAppliedToAnalyzer</c> leaves out <c>[SpecialName]</c>,
/// <c>[DefaultParameterValue]</c> and an attribute on a return value. The cases:
/// StoredAttributeTests.
/// </para>
/// <para>
/// The type system names the assembly's version as an attribute whatever it is. A compiler
/// writes 0.0.0.0 where the source sets none, so only another version shows the attribute, and
/// the same holds for the row's other values. Three more shapes a compiler writes unasked are no
/// attribute either, although the type system builds one of each: the layout of an empty struct,
/// the flags of an imported COM class's constructor and the security attribute of an assembly that
/// allows unsafe code, whose module the compiler marks as well. One someone wrote in exactly such
/// a form reads the same and is left out too.
/// </para>
/// <para>
/// A security attribute is known by its class's name alone. The type system drops one whose
/// bytes hold a value of an enum it cannot find, without a sign, so what such an attribute sets
/// by name is not read, and an answer it would change says so. The enums it sets a value of are
/// read from the bytes, which name them.
/// </para>
/// <para>
/// The type system builds a member's attributes all at once, those of the attribute rows among
/// them, so one row that cannot be decoded (<see cref="Decoding"/>) hides what the flags of its
/// member show. The pass names such a member rather than ending there.
/// </para>
/// </remarks>
public static class CompilerStoredAttributes
{
    /// <summary>
    /// What carries such an attribute, as an analyze answer names it, with the fields the
    /// attribute sets by name, or null for a security attribute, whose are not read.
    /// </summary>
    public sealed record Stored(ISymbol Carrier, IReadOnlyList<AttributeArgumentReader.NamedArgument> Sets);

    /// <summary>
    /// What a pass found: what carries the attribute, and the members that can carry it but whose
    /// attributes cannot be decoded, each as <see cref="Stored"/> names a carrier.
    /// </summary>
    public sealed record Found(IReadOnlyList<Stored> Carriers, IReadOnlyList<ISymbol> Unread);

    /// <summary>The attributes kept as flags or in table rows of the type or member that carries them.</summary>
    private static readonly IReadOnlyDictionary<string, KnownAttribute> OnMembers = Enum.GetValues<KnownAttribute>()
        .Where(known => known is not (KnownAttribute.None or KnownAttribute.PermissionSet) && !known.IsCustomAttribute())
        .ToDictionary(known => KnownAttributes.GetTypeName(known).ReflectionName);

    /// <summary>The attributes kept in the assembly's row or as its type forwards, each with what shows it.</summary>
    private static readonly IReadOnlyDictionary<string, Func<MetadataReader, AssemblyDefinition, bool>> OnTheAssembly =
        new Dictionary<string, Func<MetadataReader, AssemblyDefinition, bool>>
        {
            ["System.Reflection.AssemblyVersionAttribute"] = (_, row) => row.Version != new Version(0, 0, 0, 0),
            ["System.Reflection.AssemblyCultureAttribute"] = (metadata, row) => metadata.GetString(row.Culture).Length > 0,
            ["System.Reflection.AssemblyFlagsAttribute"] = (_, row) => (row.Flags & ~AssemblyFlags.PublicKey) != 0,
            ["System.Reflection.AssemblyAlgorithmIdAttribute"] = (_, row) =>
                row.HashAlgorithm is not (AssemblyHashAlgorithm.None or AssemblyHashAlgorithm.Sha1),
            ["System.Runtime.CompilerServices.TypeForwardedToAttribute"] = (metadata, _) =>
                metadata.ExportedTypes.Any(handle => metadata.GetExportedType(handle).IsForwarder),
        };

    /// <summary>
    /// The enums the attributes kept with a type or member take a value of, each with those
    /// attributes. The compiler stores the value as a number, so no reference row names the enum.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, KnownAttribute[]> EnumsOnMembers =
        new Dictionary<string, KnownAttribute[]>
        {
            ["System.Runtime.InteropServices.UnmanagedType"] = [KnownAttribute.MarshalAs],
            ["System.Runtime.InteropServices.VarEnum"] = [KnownAttribute.MarshalAs],
            ["System.Runtime.InteropServices.LayoutKind"] = [KnownAttribute.StructLayout],
            ["System.Runtime.InteropServices.CharSet"] = [KnownAttribute.StructLayout, KnownAttribute.DllImport],
            ["System.Runtime.InteropServices.CallingConvention"] = [KnownAttribute.DllImport],
            ["System.Runtime.CompilerServices.MethodImplOptions"] = [KnownAttribute.MethodImpl],
            ["System.Runtime.CompilerServices.MethodCodeType"] = [KnownAttribute.MethodImpl],
        };

    /// <summary>The enums the attributes kept in the assembly's row take, each with its attribute.</summary>
    private static readonly IReadOnlyDictionary<string, string> EnumsOnTheAssembly = new Dictionary<string, string>
    {
        ["System.Reflection.AssemblyNameFlags"] = "System.Reflection.AssemblyFlagsAttribute",
        ["System.Configuration.Assemblies.AssemblyHashAlgorithm"] = "System.Reflection.AssemblyAlgorithmIdAttribute",
    };

    /// <summary>The enum every security attribute's constructor takes, kept in its row as a number.</summary>
    private const string SecurityAction = "System.Security.Permissions.SecurityAction";

    /// <summary>
    /// The full names of the classes of attributes that are never an attribute row, and of the
    /// enums they take.
    /// </summary>
    private static readonly IReadOnlyList<string> KnownNames =
        [.. OnMembers.Keys, .. OnTheAssembly.Keys, .. EnumsOnMembers.Keys, .. EnumsOnTheAssembly.Keys, SecurityAction];

    /// <summary>The class of the security attribute the compiler gives an assembly that allows unsafe code.</summary>
    private const string SecurityPermission = "System.Security.Permissions.SecurityPermissionAttribute";

    /// <summary>The class of the attribute declarative security holds as XML.</summary>
    private const string PermissionSet = "System.Security.Permissions.PermissionSetAttribute";

    /// <summary>
    /// True for the class of an attribute that is never an attribute row, and for an enum such
    /// an attribute takes, so that finding it nowhere shows that nothing uses it. False for a
    /// security attribute and an enum it sets by name, which no list holds.
    /// </summary>
    public static bool IsKnown(Func<FullTypeName, bool> isTheType) =>
        KnownNames.Any(name => isTheType(new FullTypeName(name)));

    /// <summary>
    /// True for the class of an attribute ILSpyX reads from the flags of types and members,
    /// which <see cref="Of"/> reads more fully.
    /// </summary>
    public static bool IsOnMembers(FullTypeName name) => OnMembers.ContainsKey(name.ReflectionName);

    /// <summary>
    /// The full name of the one class of such an attribute, or enum such an attribute takes,
    /// whose own name is <paramref name="name"/>, a security attribute the assembly carries among
    /// them, or null.
    /// </summary>
    public static string FullNameOf(MetadataReader metadata, string name) =>
        KnownNames
            .Concat(SecurityClasses(metadata))
            .Distinct(StringComparer.Ordinal)
            .Where(full => new FullTypeName(full).Name == name)
            .Take(2)
            .ToList() is [var only] ? only : null;

    /// <summary>The full names of the classes of the security attributes the assembly carries, each once.</summary>
    public static IReadOnlyList<string> SecurityClasses(MetadataReader metadata) =>
        [.. metadata.DeclarativeSecurityAttributes
            .SelectMany(handle => SecurityClassesOf(metadata, metadata.GetDeclarativeSecurityAttribute(handle)))
            .Distinct(StringComparer.Ordinal)];

    /// <summary>
    /// What carries such an attribute of the class <paramref name="isTheClass"/> knows by name.
    /// A method can come more than once, for its parameters and its return value and for each
    /// accessor of one property.
    /// </summary>
    public static Found Of(MetadataModule module, Func<FullTypeName, bool> isTheClass)
    {
        var metadata = module.MetadataFile.Metadata;
        var results = new List<Stored>();
        var unread = new List<ISymbol>();
        if (OnMembers.FirstOrDefault(known => isTheClass(new FullTypeName(known.Key))) is { Key: not null } onMembers)
            results.AddRange(OnMembersOf(module, onMembers.Value, isTheClass, _ => true, unread));
        if (metadata.IsAssembly
            && OnTheAssembly.FirstOrDefault(known => isTheClass(new FullTypeName(known.Key))) is { Key: not null } onAssembly
            && onAssembly.Value(metadata, metadata.GetAssemblyDefinition()))
            results.Add(new(GlobalAttributeTarget.Of(metadata, EntityHandle.AssemblyDefinition), []));

        results.AddRange(OnSecurityRows(module, row =>
            SecurityClassesOf(metadata, row).Any(name => isTheClass(new FullTypeName(name)))));
        return new(results, unread);
    }

    /// <summary>
    /// What carries such an attribute that was given a value of the enum
    /// <paramref name="isTheEnum"/> knows by name, as <see cref="Of"/> names a carrier. The type
    /// system leaves a value the declaration has without the attribute out of the arguments, and
    /// builds no <c>[MethodImpl]</c> that sets a code type alone.
    /// </summary>
    public static Found GivenTheEnum(MetadataModule module, Func<FullTypeName, bool> isTheEnum)
    {
        var metadata = module.MetadataFile.Metadata;
        var results = new List<Stored>();
        var unread = new List<ISymbol>();
        if (EnumsOnMembers.FirstOrDefault(known => isTheEnum(new FullTypeName(known.Key))) is { Key: not null } onMembers)
        {
            foreach (var attribute in onMembers.Value)
            {
                var itsClass = new FullTypeName(KnownAttributes.GetTypeName(attribute).ReflectionName);
                results.AddRange(OnMembersOf(module, attribute, name => name == itsClass, TakesTheEnum, unread));
            }
        }
        if (metadata.IsAssembly
            && EnumsOnTheAssembly.FirstOrDefault(known => isTheEnum(new FullTypeName(known.Key))) is { Key: not null } onAssembly
            && OnTheAssembly[onAssembly.Value](metadata, metadata.GetAssemblyDefinition()))
            results.Add(new(GlobalAttributeTarget.Of(metadata, EntityHandle.AssemblyDefinition), []));

        var isTheAction = isTheEnum(new FullTypeName(SecurityAction));
        results.AddRange(OnSecurityRows(module, row =>
            (isTheAction && !IsTheCompilersAlone(metadata, row))
            || EnumsSetIn(metadata, row).Any(name => isTheEnum(new FullTypeName(name)))));
        return new(results, unread);

        bool TakesTheEnum(IAttribute attribute) =>
            attribute.FixedArguments.Select(argument => argument.Type)
                .Concat(attribute.NamedArguments.Select(argument => argument.Type))
                .Any(type => ReferenceFormatter.FullTypeNameOf(type) is { } name && isTheEnum(name));
    }

    /// <summary>What carries the declarative security rows <paramref name="counts"/> holds for, each once.</summary>
    private static IEnumerable<Stored> OnSecurityRows(MetadataModule module, Func<DeclarativeSecurityAttribute, bool> counts)
    {
        var metadata = module.MetadataFile.Metadata;
        foreach (var parent in metadata.DeclarativeSecurityAttributes
            .Select(handle => metadata.GetDeclarativeSecurityAttribute(handle))
            .Where(counts)
            .Select(row => row.Parent)
            .Distinct())
        {
            ISymbol carrier = parent.Kind switch
            {
                HandleKind.TypeDefinition => module.GetDefinition((TypeDefinitionHandle)parent),
                HandleKind.MethodDefinition => SymbolOf(module.GetDefinition((MethodDefinitionHandle)parent)),
                _ => GlobalAttributeTarget.Of(metadata, parent),
            };
            if (carrier is not null)
                yield return new(carrier, null);
        }
    }

    /// <summary>
    /// The types and members the type system builds an attribute of the class for that
    /// <paramref name="counts"/> holds for: the type, field or property that carries it, and for
    /// one on a parameter or a return value the method, an accessor as its property or event. A
    /// member whose attributes cannot be decoded goes into <paramref name="unread"/>.
    /// </summary>
    private static IEnumerable<Stored> OnMembersOf(MetadataModule module, KnownAttribute attribute,
        Func<FullTypeName, bool> isTheClass, Func<IAttribute, bool> counts, List<ISymbol> unread)
    {
        var types = module.TypeDefinitions;
        var methods = types.SelectMany(type => type.DeclaredMethods());
        var carried = attribute switch
        {
            KnownAttribute.Serializable or KnownAttribute.ComImport or KnownAttribute.StructLayout => Types(),
            KnownAttribute.DllImport or KnownAttribute.PreserveSig or KnownAttribute.MethodImpl => Methods(),
            KnownAttribute.FieldOffset or KnownAttribute.NonSerialized => Fields(),
            KnownAttribute.IndexerName => Properties(),
            KnownAttribute.SpecialName => Types().Concat(Methods()).Concat(Fields()).Concat(Properties()).Concat(Events()),
            KnownAttribute.MarshalAs => Fields().Concat(Parameters()).Concat(ReturnValues()),
            KnownAttribute.In or KnownAttribute.Out or KnownAttribute.Optional
                or KnownAttribute.DefaultParameterValue => Parameters(),
            _ => [],
        };
        return carried
            .Select(entry => (entry.Carrier, Ours: OursOf(entry.Carrier, entry.Attributes)))
            .Where(entry => entry.Ours.Count > 0)
            // Every member the type system lets such an attribute set by name is a field; it calls
            // one a property where it does not find the class.
            .Select(entry => new Stored(entry.Carrier, entry.Ours
                .SelectMany(ours => ours.NamedArguments)
                .Select(argument => new AttributeArgumentReader.NamedArgument(IsField: true, argument.Name))
                .Distinct()
                .ToList()));

        IEnumerable<(ISymbol Carrier, Func<IEnumerable<IAttribute>> Attributes)> Types() =>
            types.Select(type => ((ISymbol)type, (Func<IEnumerable<IAttribute>>)(() =>
                attribute == KnownAttribute.StructLayout && HasTheLayoutOfAnEmptyStruct(module, type)
                    ? [] : type.GetAttributes())));
        IEnumerable<(ISymbol Carrier, Func<IEnumerable<IAttribute>> Attributes)> Methods() =>
            methods.Select(method => (SymbolOf(method), (Func<IEnumerable<IAttribute>>)(() =>
                attribute == KnownAttribute.MethodImpl && IsAnImportedClassesConstructor(module, method)
                    ? [] : method.GetAttributes())));
        IEnumerable<(ISymbol Carrier, Func<IEnumerable<IAttribute>> Attributes)> Fields() =>
            types.SelectMany(type => type.Fields).Select(field => ((ISymbol)field, (Func<IEnumerable<IAttribute>>)field.GetAttributes));
        IEnumerable<(ISymbol Carrier, Func<IEnumerable<IAttribute>> Attributes)> Properties() =>
            types.SelectMany(type => type.Properties).Select(property => ((ISymbol)property, (Func<IEnumerable<IAttribute>>)property.GetAttributes));
        IEnumerable<(ISymbol Carrier, Func<IEnumerable<IAttribute>> Attributes)> Parameters() =>
            methods.Select(method =>
                (SymbolOf(method), (Func<IEnumerable<IAttribute>>)(() =>
                    method.Parameters.Where(Shows).SelectMany(parameter => parameter.GetAttributes()))));
        IEnumerable<(ISymbol Carrier, Func<IEnumerable<IAttribute>> Attributes)> ReturnValues() =>
            methods.Select(method => (SymbolOf(method), (Func<IEnumerable<IAttribute>>)method.GetReturnTypeAttributes));
        IEnumerable<(ISymbol Carrier, Func<IEnumerable<IAttribute>> Attributes)> Events() =>
            types.SelectMany(type => type.Events).Select(@event => ((ISymbol)@event, (Func<IEnumerable<IAttribute>>)@event.GetAttributes));
        List<IAttribute> OursOf(ISymbol carrier, Func<IEnumerable<IAttribute>> attributes)
        {
            try
            {
                return attributes().Where(IsOurs).ToList();
            }
            catch (Exception e) when (Decoding.Failed(e))
            {
                unread.Add(carrier);
                return [];
            }
        }
        // The flag of [In] stands on every in and ref readonly parameter as well. The type system
        // leaves it out there except where the method is virtual, whose parameter it reads as ref.
        bool Shows(IParameter parameter) =>
            attribute != KnownAttribute.In
            || ParameterPassing.Of(parameter).Keyword is not (ReferenceKind.In or ReferenceKind.RefReadOnly);
        bool IsOurs(IAttribute candidate) =>
            ReferenceFormatter.FullTypeNameOf(candidate.AttributeType) is { } name && isTheClass(name)
            && counts(candidate);
    }

    /// <summary>
    /// True for a struct without instance fields whose layout is the one the compiler gives such a
    /// struct, a size of 1, since the runtime takes no struct of size 0.
    /// </summary>
    private static bool HasTheLayoutOfAnEmptyStruct(MetadataModule module, ITypeDefinition type)
    {
        // The type system gives System.Void a kind of its own.
        if (type.Kind is not (TypeKind.Struct or TypeKind.Void) || type.Fields.Any(field => !field.IsStatic))
            return false;
        var row = module.MetadataFile.Metadata.GetTypeDefinition((TypeDefinitionHandle)type.MetadataToken);
        var layout = row.GetLayout();
        return (row.Attributes & (TypeAttributes.LayoutMask | TypeAttributes.StringFormatMask)) == TypeAttributes.SequentialLayout
            && layout is { Size: 1, PackingSize: 0 };
    }

    /// <summary>
    /// True for the constructor of an imported COM class with the flags the compiler gives it. C#
    /// lets nobody write that constructor; the class's other methods carry only flags someone wrote.
    /// </summary>
    private static bool IsAnImportedClassesConstructor(MetadataModule module, IMethod method)
    {
        if (!method.IsConstructor || method.IsStatic || method.DeclaringTypeDefinition is not { Kind: TypeKind.Class } type)
            return false;
        var metadata = module.MetadataFile.Metadata;
        return metadata.GetTypeDefinition((TypeDefinitionHandle)type.MetadataToken).Attributes.HasFlag(TypeAttributes.Import)
            && metadata.GetMethodDefinition((MethodDefinitionHandle)method.MetadataToken).ImplAttributes
                == (MethodImplAttributes.Runtime | MethodImplAttributes.InternalCall);
    }

    /// <summary>
    /// The full names of the attribute classes a declarative security row holds, without the
    /// attribute the compiler wrote unasked.
    /// </summary>
    private static IEnumerable<string> SecurityClassesOf(MetadataReader metadata, DeclarativeSecurityAttribute row) =>
        SecurityAttributesOf(metadata, row)
            .Where(attribute => attribute is { Class: not null, IsTheCompilers: false })
            .Select(attribute => attribute.Class);

    /// <summary>True if a declarative security row holds only what the compiler wrote unasked.</summary>
    private static bool IsTheCompilersAlone(MetadataReader metadata, DeclarativeSecurityAttribute row) =>
        SecurityAttributesOf(metadata, row) is { Count: > 0 } attributes && attributes.All(attribute => attribute.IsTheCompilers);

    /// <summary>
    /// What the attribute sets that the compiler gives an assembly that allows unsafe code: one
    /// value, a property (0x54) of type bool (0x02), its name after its length, and true.
    /// </summary>
    private static readonly byte[] SkipsVerification = [0x01, 0x54, 0x02, 0x10, .. "SkipVerification"u8, 0x01];

    /// <summary>
    /// True if the module carries the attribute the compiler gives it where it allows unsafe code.
    /// Without it, nothing made the compiler add a security attribute.
    /// </summary>
    private static bool AllowsUnsafeCode(MetadataReader metadata) =>
        metadata.GetCustomAttributes(EntityHandle.ModuleDefinition).Any(handle =>
        {
            try
            {
                return metadata.GetCustomAttribute(handle).GetAttributeType(metadata).GetFullTypeName(metadata).ReflectionName
                    == "System.Security.UnverifiableCodeAttribute";
            }
            catch (Exception e) when (Decoding.Failed(e))
            {
                return false;
            }
        });

    /// <summary>
    /// The attributes a declarative security row holds, each with its class's full name, or null
    /// where it cannot be read, and whether it is the one the compiler writes unasked, which shares
    /// a row with those written for the same action. The compiler writes one, so a second of its
    /// form is one someone wrote. The row's bytes begin with a period and the count of attributes,
    /// each with its class's name as reflection writes it and the length of what it sets, or are
    /// the XML of one permission set.
    /// </summary>
    private static IReadOnlyList<(string Class, bool IsTheCompilers)> SecurityAttributesOf(
        MetadataReader metadata, DeclarativeSecurityAttribute row)
    {
        var canBeTheCompilers = row.Parent.Kind == HandleKind.AssemblyDefinition
            && row.Action == DeclarativeSecurityAction.RequestMinimum
            && AllowsUnsafeCode(metadata);
        var attributes = new List<(string, bool)>();
        try
        {
            var bytes = metadata.GetBlobReader(row.PermissionSet);
            if (bytes.RemainingBytes == 0)
                return attributes;
            if (bytes.ReadByte() != '.')
                return [(PermissionSet, false)];
            var count = bytes.ReadCompressedInteger();
            for (var i = 0; i < count; i++)
            {
                // Added before it is read, since a row that breaks off holds the attribute all the same.
                attributes.Add((null, false));
                var name = bytes.ReadSerializedString()?.Split(',')[0].Trim();
                attributes[^1] = (name, false);
                var sets = bytes.ReadBytes(bytes.ReadCompressedInteger());
                if (canBeTheCompilers && name == SecurityPermission && sets.AsSpan().SequenceEqual(SkipsVerification))
                {
                    attributes[^1] = (name, true);
                    canBeTheCompilers = false;
                }
            }
        }
        catch (BadImageFormatException)
        {
        }
        return attributes;
    }

    /// <summary>
    /// The full names of the enums a declarative security row's attributes set a value of. The
    /// bytes write such a value after its enum's name, which follows the byte 0x55, so the name is
    /// found without reading the values before it, whose width only their enum's library holds.
    /// </summary>
    private static IReadOnlyList<string> EnumsSetIn(MetadataReader metadata, DeclarativeSecurityAttribute row)
    {
        var names = new List<string>();
        try
        {
            var bytes = metadata.GetBlobReader(row.PermissionSet);
            if (bytes.RemainingBytes == 0 || bytes.ReadByte() != '.')
                return names;
            while (bytes.RemainingBytes > 0)
            {
                if (bytes.ReadByte() != 0x55)
                    continue;
                var after = bytes.Offset;
                if (bytes.TryReadCompressedInteger(out var length) && length > 0 && length <= bytes.RemainingBytes)
                    names.Add(bytes.ReadUTF8(length).Split(',')[0].Trim());
                bytes.Offset = after;
            }
        }
        // A row whose bytes lie outside the assembly's names no enum.
        catch (BadImageFormatException)
        {
        }
        return names;
    }

    /// <summary>A method as the analyzers report it: an accessor as its property or event.</summary>
    private static ISymbol SymbolOf(IMethod method) => (ISymbol)method.AccessorOwner ?? method;
}
