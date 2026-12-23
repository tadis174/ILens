using System.Collections.Immutable;
using System.Reflection.Metadata;
using ICSharpCode.Decompiler.TypeSystem;

namespace ILens;

/// <summary>
/// Reads the arguments of a custom attribute that the decompiler's type system gives up on, from
/// the attribute's bytes (ECMA-335 II.23.3), its constructor's parameters and the bytes each
/// enum's value takes, which <see cref="AttributeArgumentReader.EnumSizesOf"/> works out. A value
/// of an enum whose assembly was not read comes back as a number.
/// </summary>
internal sealed class AttributeValueReader
{
    private readonly ICompilation _compilation;
    private readonly SimpleTypeResolveContext _context;
    private readonly Queue<int> _enumSizes;
    private BlobReader _reader;

    private AttributeValueReader(MetadataModule module, BlobHandle value, IEnumerable<int> enumSizes)
    {
        _compilation = module.Compilation;
        _context = new SimpleTypeResolveContext(module);
        _enumSizes = new Queue<int>(enumSizes);
        _reader = module.MetadataFile.Metadata.GetBlobReader(value);
    }

    /// <summary>
    /// The arguments of the attribute with the bytes <paramref name="value"/>, applied through
    /// <paramref name="constructor"/>. Throws what <see cref="Decoding.Failed"/> takes, or a
    /// ReflectionNameParseException, for bytes that hold no such attribute.
    /// </summary>
    public static CustomAttributeValue<IType> Read(
        MetadataModule module, BlobHandle value, IMethod constructor, IEnumerable<int> enumSizes)
    {
        var values = new AttributeValueReader(module, value, enumSizes);
        if (values._reader.ReadUInt16() != 1)
            throw new BadImageFormatException();

        var positional = ImmutableArray.CreateBuilder<CustomAttributeTypedArgument<IType>>();
        foreach (var parameter in constructor.Parameters)
            positional.Add(values.ReadValue(parameter.Type));

        var named = ImmutableArray.CreateBuilder<CustomAttributeNamedArgument<IType>>();
        for (var left = values._reader.ReadUInt16(); left > 0; left--)
        {
            var kind = (CustomAttributeNamedArgumentKind)values._reader.ReadByte();
            var type = values.ReadStatedType();
            var name = values._reader.ReadSerializedString();
            var argument = values.ReadValue(type);
            named.Add(new(name, kind, argument.Type, argument.Value));
        }
        // A width left over was read for a value taken here for something else.
        if (values._enumSizes.Count > 0)
            throw new BadImageFormatException();
        return new(positional.ToImmutable(), named.ToImmutable());
    }

    /// <summary>A value of <paramref name="type"/>, with the type it states itself where that is object.</summary>
    private CustomAttributeTypedArgument<IType> ReadValue(IType type)
    {
        type = Plain(type);
        if (CodeOf(type) == KnownTypeCode.Object)
            type = ReadStatedType();
        if (type is ArrayType array)
            return new(array, ReadElements(array.ElementType));
        return CodeOf(type) switch
        {
            KnownTypeCode.Type => new(type, _reader.ReadSerializedString() is { } name ? TypeNamed(name) : null),
            KnownTypeCode.String => new(type, _reader.ReadSerializedString()),
            var code => new(type, ReadPrimitive(code) ?? ReadEnum(type)),
        };
    }

    /// <summary>
    /// A parameter's type as the constructor's signature holds it, without the nullable
    /// annotations its attributes add, which C# does not take in <c>new Type[]</c>.
    /// </summary>
    private IType Plain(IType type) => type is ArrayType array
        ? new ArrayType(_compilation, Plain(array.ElementType))
        : type.ChangeNullability(Nullability.Oblivious);

    /// <summary>
    /// Which of the core library's types <paramref name="type"/> is. One the type system did not
    /// find, as where the library that defines it was not read, is told by its name.
    /// </summary>
    private static KnownTypeCode CodeOf(IType type)
    {
        if (type.Kind == TypeKind.Dynamic)
            return KnownTypeCode.Object;
        if (type.GetDefinition() is { } definition)
            return definition.KnownTypeCode;
        return type is { Namespace: "System", DeclaringType: null, TypeParameterCount: 0 }
            && Enum.TryParse<KnownTypeCode>(type.Name, out var code)
            ? code
            : KnownTypeCode.None;
    }

    /// <summary>The elements of an array, or null for a null array.</summary>
    private object ReadElements(IType elementType)
    {
        var count = _reader.ReadUInt32();
        if (count == uint.MaxValue)
            return null;
        // Every element takes a byte or more.
        if (count > _reader.RemainingBytes)
            throw new BadImageFormatException();
        var elements = ImmutableArray.CreateBuilder<CustomAttributeTypedArgument<IType>>((int)count);
        for (var left = count; left > 0; left--)
            elements.Add(ReadValue(elementType));
        return elements.ToImmutable();
    }

    /// <summary>
    /// An enum's value. One whose underlying type is not known is read as a byte or a signed
    /// number of the bytes it takes, as most enums of that width are declared.
    /// </summary>
    private object ReadEnum(IType type)
    {
        if (!_enumSizes.TryDequeue(out var size))
            throw new BadImageFormatException();
        var underlying = type.GetDefinition()?.EnumUnderlyingType?.GetDefinition()?.KnownTypeCode ?? size switch
        {
            1 => KnownTypeCode.Byte,
            2 => KnownTypeCode.Int16,
            4 => KnownTypeCode.Int32,
            _ => KnownTypeCode.Int64,
        };
        return ReadPrimitive(underlying) ?? throw new BadImageFormatException();
    }

    /// <summary>A value of a primitive type, or null for any other type.</summary>
    private object ReadPrimitive(KnownTypeCode code) => code switch
    {
        KnownTypeCode.Boolean => _reader.ReadBoolean(),
        KnownTypeCode.Char => _reader.ReadChar(),
        KnownTypeCode.SByte => _reader.ReadSByte(),
        KnownTypeCode.Byte => _reader.ReadByte(),
        KnownTypeCode.Int16 => _reader.ReadInt16(),
        KnownTypeCode.UInt16 => _reader.ReadUInt16(),
        KnownTypeCode.Int32 => _reader.ReadInt32(),
        KnownTypeCode.UInt32 => _reader.ReadUInt32(),
        KnownTypeCode.Int64 => _reader.ReadInt64(),
        KnownTypeCode.UInt64 => _reader.ReadUInt64(),
        KnownTypeCode.Single => _reader.ReadSingle(),
        KnownTypeCode.Double => _reader.ReadDouble(),
        _ => null,
    };

    /// <summary>A type the bytes state themselves: of a named argument, or of a value passed as an object.</summary>
    private IType ReadStatedType()
    {
        var code = (SerializationTypeCode)_reader.ReadByte();
        return code switch
        {
            SerializationTypeCode.Type => _compilation.FindType(KnownTypeCode.Type),
            SerializationTypeCode.TaggedObject => _compilation.FindType(KnownTypeCode.Object),
            SerializationTypeCode.SZArray => new ArrayType(_compilation, ReadStatedType()),
            SerializationTypeCode.Enum => TypeNamed(_reader.ReadSerializedString() ?? throw new BadImageFormatException()),
            >= SerializationTypeCode.Boolean and <= SerializationTypeCode.String =>
                _compilation.FindType(Enum.Parse<KnownTypeCode>(code.ToString())),
            _ => throw new BadImageFormatException(),
        };
    }

    private IType TypeNamed(string name) => ReflectionHelper.ParseReflectionName(name, _context);
}
