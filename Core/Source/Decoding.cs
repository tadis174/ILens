using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Runtime.CompilerServices;
using ICSharpCode.Decompiler.Disassembler;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.Decompiler.TypeSystem;
using ICSharpCode.Decompiler.TypeSystem.Implementation;

namespace ILens;

/// <summary>
/// Whether an exception thrown while a row is read through the decompiler's type system says
/// that the row cannot be decoded. Such a row comes from a tool that guards an assembly against
/// decompiling, or from a damaged file. A pass over the method bodies reads on past it.
/// </summary>
/// <remarks>
/// Library behavior, read in ICSharpCode.Decompiler 11.3.0.10298: the metadata reader throws
/// BadImageFormatException for a row it cannot read, but the type system's own types throw
/// ArgumentException for a signature they cannot be built from, as <c>ParameterizedType</c>'s
/// constructor does for a count of type arguments that does not match the generic type.
/// <c>ArrayType</c>'s constructor throws nothing for a rank outside 1 to 32: it clamps the rank
/// into that range and keeps the rank the row gives as <c>OriginalDimensions</c>, which
/// <c>ArrayType.VisitChildren</c> drops where it rebuilds the array with another element type, as
/// a specialization or a substitution of type arguments does. The decompiler writes such an array,
/// where the code names its type, with a comment that names both ranks. An array of rank 0 then
/// reads as one of rank 1, a type the row does not name, and a member reference whose signature
/// names one resolves to a declared member of rank 1 where the class declares one: the runtime
/// rejects an array of rank 0 as a bad image, and finds no method for such a reference. So a row
/// whose own signature names an array outside that range is read as a row that cannot be decoded
/// (<see cref="BadRow"/>), by its handle where a pass resolves a token
/// (<see cref="OrNull{T}(MetadataModule, EntityHandle, Func{T})"/>), by the definition's handle
/// where it holds a member (<see cref="Checked{T}"/>), and by the class's own row where
/// it walks base types (<see cref="DirectBases"/>, <see cref="Walked"/>). A question about a
/// member whose own declaration names one is an error (<see cref="Unreadable"/>), and the answers
/// that show code name the methods whose code names one (<see cref="MethodsNamingRefusedRanks"/>),
/// since the decompiler writes such an array with the rank it clamped to. The cases: ZeroRankTests
/// and UndecodableBaseTests.
/// </remarks>
internal static class Decoding
{
    /// <summary>The highest rank the runtime takes for an array.</summary>
    private const int MaxRank = 32;

    /// <summary>
    /// True where <paramref name="e"/>, thrown while a row was resolved or a signature decoded
    /// through the decompiler's type system, says that the row cannot be decoded.
    /// </summary>
    public static bool Failed(Exception e) => e is BadImageFormatException or ArgumentException;

    /// <summary>
    /// What <paramref name="resolve"/> gives, or null where it throws what <see cref="Failed"/>
    /// takes or gives a type or member that <see cref="Checked{T}"/> refuses, so that a row that
    /// cannot be decoded names nothing. Only the resolution runs inside the catch, so that a fault
    /// in reading a declaration afterwards stays an error. A resolution of a token goes through
    /// <see cref="OrNull{T}(MetadataModule, EntityHandle, Func{T})"/>, which reads the token's row.
    /// </summary>
    public static T OrNull<T>(Func<T> resolve) where T : class
    {
        try
        {
            return Checked(resolve());
        }
        catch (Exception e) when (Failed(e))
        {
            return null;
        }
    }

    /// <summary>
    /// Null where the row of <paramref name="token"/> in <paramref name="module"/> names an array
    /// whose rank the runtime refuses (<see cref="BadRow"/>), and otherwise as
    /// <see cref="OrNull{T}(Func{T})"/> answers for <paramref name="resolve"/>.
    /// </summary>
    public static T OrNull<T>(MetadataModule module, EntityHandle token, Func<T> resolve) where T : class =>
        BadRow(module, token) ? null : OrNull(resolve);

    /// <summary>
    /// A BadImageFormatException, which <see cref="Failed"/> takes, where the row of
    /// <paramref name="token"/> in <paramref name="module"/> names an array whose rank the runtime
    /// refuses; otherwise nothing. For a pass that resolves the token inside a catch of its own.
    /// </summary>
    public static void CheckRow(MetadataModule module, EntityHandle token)
    {
        if (BadRow(module, token))
            throw BadRank();
    }

    /// <summary>
    /// <paramref name="symbol"/> as it is, where it is a type or a member whose definition's row
    /// and whose types name no array of a rank the runtime refuses; a BadImageFormatException,
    /// which <see cref="Failed"/> takes, where they name one.
    /// </summary>
    public static T Checked<T>(T symbol)
    {
        var bad = symbol switch
        {
            IMember member => BadRow(member.MemberDefinition) || ClampedRank(member),
            IType type => ClampedRank(type),
            _ => false,
        };
        return bad ? throw BadRank() : symbol;
    }

    /// <summary>
    /// The direct base types of <paramref name="type"/> as ILSpy's <c>DirectBaseTypes</c> reads
    /// them, or a BadImageFormatException, which <see cref="Failed"/> takes, where the row of its
    /// class names a base type that cannot be decoded or a base type reads as such.
    /// </summary>
    public static IReadOnlyList<IType> DirectBases(IType type)
    {
        if (BasesBad(type.GetDefinition()))
            throw BadRank();
        return [.. type.DirectBaseTypes.Select(Checked)];
    }

    /// <summary>
    /// The types of <paramref name="walk"/>, one of ILSpy's walks over base types such as
    /// <c>GetAllBaseTypes</c>, or an ArgumentException, which <see cref="Failed"/> takes and
    /// which names the class as TypeWalker.DirectBases names it, where the walk passed a class
    /// whose row names a base type that cannot be decoded. ILSpy's walks read such a class
    /// without an error.
    /// </summary>
    public static IReadOnlyList<T> Walked<T>(IEnumerable<T> walk) where T : IType
    {
        var types = walk.ToList();
        return types.Select(type => type.GetDefinition()).FirstOrDefault(BasesBad) is { } undecodable
            ? throw new ArgumentException(
                $"The base types of {ReferenceFormatter.FormatTypeName(undecodable)} cannot be decoded.", BadRank())
            : types;
    }

    /// <summary>
    /// True where <paramref name="type"/> is an array whose rank the type system clamped and that
    /// still carries the rank the row gives, a type the row does not name. The answers write it as
    /// <c>?</c> and no type pattern fits it.
    /// </summary>
    public static bool IsClamped(IType type) =>
        type is ArrayType array && array.OriginalDimensions != array.Dimensions;

    /// <summary>
    /// The error for a question about <paramref name="member"/>, named <paramref name="name"/>,
    /// where its own declaration names an array whose rank the runtime refuses, so that ILens
    /// cannot read its signature; null otherwise. The decompiler's type system reads such an array
    /// with the nearest rank the runtime takes, so a lookup would otherwise answer for a member
    /// the row does not declare, and who uses it would miss every call, since a call names it
    /// through a row that cannot be decoded either.
    /// </summary>
    public static ArgumentException Unreadable(IMember member, string name) =>
        DeclarationUnreadable(member)
            ? new ArgumentException($"{name} cannot be read: its declaration names an array of a rank the runtime refuses.")
            : null;

    /// <summary>
    /// True where <paramref name="member"/>'s own declaration names an array whose rank the runtime
    /// refuses, read from its definition's row, so that a member specialized or inherited through
    /// a constructed type, whose arrays the type system rebuilt without the row's rank, counts as
    /// well. No hint of parameter or return types fits such a member.
    /// </summary>
    public static bool DeclarationUnreadable(IMember member) =>
        BadRow(member.MemberDefinition) || ClampedRank(member);

    /// <summary>
    /// True where <paramref name="type"/> holds, anywhere in it, an array whose rank the type
    /// system clamped (<see cref="IsClamped"/>). No type pattern fits such a type.
    /// </summary>
    public static bool HoldsClamped(IType type) => ClampedRank(type);

    /// <summary>
    /// True where <paramref name="parameter"/> belongs to a member specialized or inherited
    /// through a constructed type and the same parameter of its definition holds an array whose
    /// rank the type system clamped: the specialization rebuilt that array without the row's
    /// rank, so the parameter's own type no longer shows it.
    /// </summary>
    public static bool ClampedInDefinition(IParameter parameter)
    {
        if (parameter.Owner is not IParameterizedMember owner
            || owner.MemberDefinition is not IParameterizedMember definition
            || ReferenceEquals(owner, definition))
            return false;
        var index = owner.Parameters.ToList().IndexOf(parameter);
        return index >= 0 && index < definition.Parameters.Count && ClampedRank(definition.Parameters[index].Type);
    }

    /// <summary>
    /// <see cref="ClampedInDefinition"/> for <paramref name="member"/>'s return type.
    /// </summary>
    public static bool ReturnClampedInDefinition(IMember member) =>
        !ReferenceEquals(member, member.MemberDefinition) && member.MemberDefinition is { } definition
            && ClampedRank(definition.ReturnType);

    /// <summary>
    /// Every method of <paramref name="file"/> whose code or own signature names an array whose
    /// rank the runtime refuses: in its signature, in its local variables' signature, or in a
    /// row an instruction of its body names. The decompiler writes such an array with the nearest
    /// rank the runtime takes, with a comment that names both ranks only where the code names the
    /// array's type, and without one where it only calls the array's constructor, so the answers
    /// that show code end with a line naming these methods (<see cref="Line"/>). A body the IL
    /// reader cannot read to its end is read up to the break, which
    /// <see cref="BrokenBodies"/> reports.
    /// </summary>
    public static IReadOnlySet<MethodDefinitionHandle> MethodsNamingRefusedRanks(MetadataFile file)
    {
        var metadata = file.Metadata;
        var found = new HashSet<MethodDefinitionHandle>();
        // A body names a row of these tables alone, so where none of them names such an array,
        // no method does, and the bodies need no reading.
        if (!AnyRowBad(metadata))
            return found;
        foreach (var handle in metadata.MethodDefinitions)
        {
            if (BadRow(metadata, handle))
            {
                found.Add(handle);
                continue;
            }
            var definition = metadata.GetMethodDefinition(handle);
            if (definition.RelativeVirtualAddress == 0)
                continue;
            try
            {
                var body = file.GetMethodBody(definition.RelativeVirtualAddress);
                if (BadRow(metadata, body.LocalSignature) || BodyNamesBadRow(metadata, body.GetILReader()))
                    found.Add(handle);
            }
            catch (BadImageFormatException)
            {
                // A header the IL reader cannot read is BrokenBodies' to report.
            }
        }
        return found;
    }

    /// <summary>
    /// The line for <paramref name="names"/>, the methods of an answer's scope that
    /// <see cref="MethodsNamingRefusedRanks"/> finds, each as the answer names it, distinct and
    /// sorted, or null for none, named and counted as <see cref="BrokenBodies.Line"/> names them.
    /// </summary>
    public static string Line(IReadOnlyList<string> names, bool methodsOnly)
    {
        const string what = "an array of a rank the runtime refuses, written with the nearest rank it takes";
        if (names.Count == 0)
            return null;
        if (names.Count == 1)
            return $"Not checked: {names[0]} names {what}";
        var more = names.Count - BrokenBodies.Named;
        return $"Not checked: {names.Count} {(methodsOnly ? "methods" : "members")} name {what}: " +
            string.Join(", ", names.Take(BrokenBodies.Named)) + (more > 0 ? $" and {more} more" : "");
    }

    /// <summary>
    /// True where a row of a table that a signature or an instruction can name with a type of its
    /// own, a type specification, a member reference, a method specification, a method, a field
    /// or a standalone signature, names an array whose rank the runtime refuses. A type
    /// definition or reference names no such array of its own.
    /// </summary>
    private static bool AnyRowBad(MetadataReader metadata)
    {
        IEnumerable<EntityHandle> Rows(TableIndex table, Func<int, EntityHandle> handle) =>
            Enumerable.Range(1, metadata.GetTableRowCount(table)).Select(handle);
        return Rows(TableIndex.TypeSpec, row => MetadataTokens.TypeSpecificationHandle(row))
            .Concat(metadata.MemberReferences.Select(handle => (EntityHandle)handle))
            .Concat(Rows(TableIndex.MethodSpec, row => MetadataTokens.MethodSpecificationHandle(row)))
            .Concat(metadata.MethodDefinitions.Select(handle => (EntityHandle)handle))
            .Concat(metadata.FieldDefinitions.Select(handle => (EntityHandle)handle))
            .Concat(Rows(TableIndex.StandAloneSig, row => MetadataTokens.StandaloneSignatureHandle(row)))
            .Any(handle => BadRow(metadata, handle));
    }

    /// <summary>
    /// True where an instruction <paramref name="reader"/> reads names a row that
    /// <see cref="BadRow(MetadataReader, EntityHandle)"/> reads as naming such an array. Reads up
    /// to an instruction whose operand runs past the end of the code.
    /// </summary>
    private static bool BodyNamesBadRow(MetadataReader metadata, BlobReader reader)
    {
        while (reader.RemainingBytes > 0)
        {
            var type = reader.DecodeOpCode().GetOperandType();
            switch (type)
            {
                case OperandType.Field or OperandType.Method or OperandType.Tok or OperandType.Type or OperandType.Sig:
                    if (reader.RemainingBytes < 4)
                        return false;
                    var token = reader.ReadInt32();
                    // A token of no table a row can name, as a guarded assembly can write, names nothing.
                    if ((token >> 24) is 0x70 or 0x00)
                        continue;
                    EntityHandle handle;
                    try
                    {
                        handle = MetadataTokens.EntityHandle(token);
                    }
                    catch (ArgumentException)
                    {
                        continue;
                    }
                    if (BadRow(metadata, handle))
                        return true;
                    break;
                case OperandType.Switch:
                    if (reader.RemainingBytes < 4)
                        return false;
                    var targets = 4L * reader.ReadUInt32();
                    if (targets > reader.RemainingBytes)
                        return false;
                    reader.Offset += (int)targets;
                    break;
                default:
                    var size = BrokenBodies.SizeOf(type);
                    if (size > reader.RemainingBytes)
                        return false;
                    reader.Offset += size;
                    break;
            }
        }
        return false;
    }

    private static BadImageFormatException BadRank() =>
        new("The signature names an array of a rank the runtime refuses.");

    /// <summary>
    /// True where the row of <paramref name="entity"/>'s definition names an array whose rank the
    /// runtime refuses.
    /// </summary>
    private static bool BadRow(IEntity entity) =>
        entity?.ParentModule?.MetadataFile?.Metadata is { } metadata && BadRow(metadata, entity.MetadataToken);

    private static bool BadRow(MetadataModule module, EntityHandle token) =>
        module.MetadataFile?.Metadata is { } metadata && BadRow(metadata, token);

    /// <summary>
    /// True where the class's row names a base class or an interface that cannot be decoded,
    /// cached by the class's row, since the walks over every class ask it of each base type.
    /// </summary>
    private static bool BasesBad(ITypeDefinition definition)
    {
        if (definition?.ParentModule?.MetadataFile?.Metadata is not { } metadata
            || definition.MetadataToken.IsNil || definition.MetadataToken.Kind != HandleKind.TypeDefinition)
            return false;
        var handle = (TypeDefinitionHandle)definition.MetadataToken;
        var known = Bases.GetValue(metadata, _ => new());
        if (known.TryGetValue(handle, out var bad))
            return bad;
        var row = metadata.GetTypeDefinition(handle);
        bad = BadRow(metadata, row.BaseType)
            || row.GetInterfaceImplementations().Any(implementation =>
                BadRow(metadata, metadata.GetInterfaceImplementation(implementation).Interface));
        known.TryAdd(handle, bad);
        return bad;
    }

    private static readonly ConditionalWeakTable<MetadataReader, ConcurrentDictionary<TypeDefinitionHandle, bool>> Bases = new();

    private static readonly ConditionalWeakTable<MetadataReader, ConcurrentDictionary<EntityHandle, bool>> Rows = new();

    /// <summary>
    /// True where the row of <paramref name="handle"/> names, in its own signature or in the type
    /// specification it names, an array whose rank the runtime refuses.
    /// </summary>
    internal static bool BadRow(MetadataReader metadata, EntityHandle handle)
    {
        if (handle.IsNil)
            return false;
        var known = Rows.GetValue(metadata, _ => new());
        if (known.TryGetValue(handle, out var bad))
            return bad;
        // A row that names itself through a chain of rows reads as fine while it is being read,
        // and a result that rests on such a reading is not kept, since the row read as fine
        // may hold such an array beside the loop.
        Reading ??= [];
        if (!Reading.Add((metadata, handle)))
        {
            LoopsMet++;
            return false;
        }
        var loopsBefore = LoopsMet;
        try
        {
            bad = Read(metadata, handle);
        }
        finally
        {
            Reading.Remove((metadata, handle));
        }
        if (bad || LoopsMet == loopsBefore)
            known.TryAdd(handle, bad);
        return bad;
    }

    /// <summary>The rows this thread is reading, so that a chain of rows that loops ends.</summary>
    [ThreadStatic]
    private static HashSet<(MetadataReader, EntityHandle)> Reading;

    /// <summary>How often this thread met a row it was reading already.</summary>
    [ThreadStatic]
    private static int LoopsMet;

    private static bool Read(MetadataReader metadata, EntityHandle handle)
    {
        var provider = new RankProvider(metadata);
        try
        {
            switch (handle.Kind)
            {
                case HandleKind.TypeSpecification:
                    return metadata.GetTypeSpecification((TypeSpecificationHandle)handle).DecodeSignature(provider, null);
                case HandleKind.MemberReference:
                    var reference = metadata.GetMemberReference((MemberReferenceHandle)handle);
                    return BadRow(metadata, reference.Parent)
                        || (reference.GetKind() == MemberReferenceKind.Field
                            ? reference.DecodeFieldSignature(provider, null)
                            : Bad(reference.DecodeMethodSignature(provider, null)));
                case HandleKind.MethodSpecification:
                    var specification = metadata.GetMethodSpecification((MethodSpecificationHandle)handle);
                    return BadRow(metadata, specification.Method)
                        || specification.DecodeSignature(provider, null).Any(argument => argument);
                case HandleKind.MethodDefinition:
                    return Bad(metadata.GetMethodDefinition((MethodDefinitionHandle)handle).DecodeSignature(provider, null));
                case HandleKind.FieldDefinition:
                    return metadata.GetFieldDefinition((FieldDefinitionHandle)handle).DecodeSignature(provider, null);
                case HandleKind.PropertyDefinition:
                    return Bad(metadata.GetPropertyDefinition((PropertyDefinitionHandle)handle).DecodeSignature(provider, null));
                case HandleKind.EventDefinition:
                    return BadRow(metadata, metadata.GetEventDefinition((EventDefinitionHandle)handle).Type);
                case HandleKind.StandaloneSignature:
                    var standalone = metadata.GetStandaloneSignature((StandaloneSignatureHandle)handle);
                    return standalone.GetKind() == StandaloneSignatureKind.LocalVariables
                        ? standalone.DecodeLocalSignature(provider, null).Any(local => local)
                        : Bad(standalone.DecodeMethodSignature(provider, null));
                default:
                    return false;
            }
        }
        catch (BadImageFormatException)
        {
            // A signature the metadata reader cannot read is the type system's error to report.
            return false;
        }
    }

    private static bool Bad(MethodSignature<bool> signature) =>
        signature.ReturnType || signature.ParameterTypes.Any(type => type);

    /// <summary>Reads a signature as whether it names an array whose rank the runtime refuses.</summary>
    private sealed class RankProvider(MetadataReader metadata) : ISignatureTypeProvider<bool, object>
    {
        public bool GetArrayType(bool elementType, ArrayShape shape) =>
            elementType || shape.Rank < 1 || shape.Rank > MaxRank;

        public bool GetByReferenceType(bool elementType) => elementType;
        public bool GetFunctionPointerType(MethodSignature<bool> signature) => Bad(signature);
        public bool GetGenericInstantiation(bool genericType, ImmutableArray<bool> typeArguments) =>
            genericType || typeArguments.Any(argument => argument);
        public bool GetGenericMethodParameter(object genericContext, int index) => false;
        public bool GetGenericTypeParameter(object genericContext, int index) => false;
        public bool GetModifiedType(bool modifier, bool unmodifiedType, bool isRequired) => modifier || unmodifiedType;
        public bool GetPinnedType(bool elementType) => elementType;
        public bool GetPointerType(bool elementType) => elementType;
        public bool GetPrimitiveType(PrimitiveTypeCode typeCode) => false;
        public bool GetSZArrayType(bool elementType) => elementType;
        public bool GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => false;
        public bool GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => false;
        public bool GetTypeFromSpecification(MetadataReader reader, object genericContext,
            TypeSpecificationHandle handle, byte rawTypeKind) => BadRow(metadata, handle);
    }

    /// <summary>
    /// True where <paramref name="member"/> names an array whose rank the type system clamped, in
    /// its declaring type, its type, its parameters or its type arguments. A member built for an
    /// array type, such as its Get, has no row of its own to read.
    /// </summary>
    private static bool ClampedRank(IMember member)
    {
        if (ClampedRank(member.DeclaringType) || ClampedRank(member.ReturnType))
            return true;
        if (member is IParameterizedMember parameterized && parameterized.Parameters.Any(parameter => ClampedRank(parameter.Type)))
            return true;
        return member is IMethod method && method.TypeArguments.Any(argument => ClampedRank(argument));
    }

    /// <summary>
    /// True where <paramref name="type"/> holds an array whose rank the type system clamped and
    /// still carries the rank the row gives.
    /// </summary>
    private static bool ClampedRank(IType type, int depth = 0)
    {
        // A signature nests types only as deep as the metadata writes it; the bound keeps a
        // malformed one from recursing without end.
        if (type is null || depth > 64)
            return false;
        return type switch
        {
            ArrayType array when array.OriginalDimensions != array.Dimensions => true,
            TypeWithElementType withElement => ClampedRank(withElement.ElementType, depth + 1),
            ParameterizedType parameterized => parameterized.TypeArguments.Any(argument => ClampedRank(argument, depth + 1)),
            TupleType tuple => tuple.ElementTypes.Any(element => ClampedRank(element, depth + 1)),
            FunctionPointerType pointer => ClampedRank(pointer.ReturnType, depth + 1)
                || pointer.ParameterTypes.Any(parameter => ClampedRank(parameter, depth + 1)),
            _ => false,
        };
    }
}
