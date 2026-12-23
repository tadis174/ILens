using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.CSharp.Syntax;
using ICSharpCode.Decompiler.CSharp.Transforms;
using ICSharpCode.Decompiler.IL;
using ICSharpCode.Decompiler.Semantics;
using ICSharpCode.Decompiler.TypeSystem;
using Attribute = ICSharpCode.Decompiler.CSharp.Syntax.Attribute;

namespace ILens;

/// <summary>
/// A step of every decompiler ILens builds (<see cref="DecompilerSteps"/>), which writes the
/// arguments of an attribute where the decompiler writes
/// <c>/*Could not decode attribute arguments.*/</c> in place of all of them. It does so where one
/// is a value of an enum whose assembly was not read, since only that assembly says how many
/// bytes the value takes, and on a generic attribute class where the decoder of the metadata
/// library does not get past a type argument. <see cref="AttributeArgumentReader"/> works the
/// widths out from the attribute's bytes, so the arguments are written as elsewhere, and a value
/// of an enum that was not read as a number, <c>[Label(typeof(Subject), (Finish)1)]</c>.
/// The comment stays where the bytes can be read in more than one way or in none, and where the
/// attribute's row is not told with certainty.
/// </summary>
/// <remarks>
/// Library behavior, read in ICSharpCode.Decompiler 11.3.0.10298: TypeSystemAstBuilder.ConvertAttribute
/// writes an ErrorExpression where an attribute has decode errors and marks the attribute with its
/// constructor, not with its row, so the row is found through the declaration that carries the
/// attribute: a declaration's attributes are written in the order of their rows, and those of one
/// class are left out together. The cases: AttributeArgumentTests.
/// </remarks>
internal sealed class AttributeArguments : IAstTransform
{
    // A decompiler reads one module.
    private AttributeArgumentReader _widths;

    public void Run(AstNode rootNode, TransformContext context)
    {
        // Listed first, since writing the arguments of one changes the tree.
        foreach (var attribute in rootNode.DescendantsAndSelf.OfType<Attribute>().Where(IsUnread).ToList())
        {
            if (ConstructorOf(attribute) is not { } constructor || Decoded(attribute, constructor, context) is not { } value)
                continue;
            var written = context.TypeSystemAstBuilder.ConvertAttribute(new ReadAttribute(constructor, value));
            attribute.Arguments.Clear();
            written.Arguments.MoveTo(attribute.Arguments);
            attribute.HasArgumentList = written.HasArgumentList;
        }
    }

    private static bool IsUnread(Attribute attribute) => attribute.Arguments.Any(argument => argument is ErrorExpression);

    private static IMethod ConstructorOf(Attribute attribute) =>
        (attribute.GetResolveResult() as MemberResolveResult)?.Member as IMethod;

    /// <summary>The arguments of <paramref name="attribute"/>, or null where they are not known.</summary>
    private CustomAttributeValue<IType>? Decoded(Attribute attribute, IMethod constructor, TransformContext context)
    {
        var module = (MetadataModule)context.TypeSystem.MainModule;
        var metadata = module.MetadataFile.Metadata;
        try
        {
            if (RowOf(attribute, constructor, module) is not { } row)
                return null;
            var stored = metadata.GetCustomAttribute(row);
            _widths ??= new AttributeArgumentReader(module);
            return _widths.EnumSizesOf(stored) is { } sizes
                ? AttributeValueReader.Read(module, stored.Value, constructor, sizes)
                : null;
        }
        catch (Exception e) when (Decoding.Failed(e) || e is ReflectionNameParseException)
        {
            return null;
        }
    }

    /// <summary>
    /// The attribute's row: the one that stands among the carrier's rows of this constructor where
    /// the attribute stands among the attributes written with it. Null where the two differ in number.
    /// </summary>
    private static CustomAttributeHandle? RowOf(Attribute attribute, IMethod constructor, MetadataModule module)
    {
        if (attribute.Parent is not AttributeSection section
            || CarrierOf(section, module.MetadataFile.Metadata) is not { IsNil: false } carrier)
            return null;

        var metadata = module.MetadataFile.Metadata;
        var written = section.Parent.Children.OfType<AttributeSection>()
            .Where(other => other.AttributeTarget == section.AttributeTarget)
            .SelectMany(other => other.Attributes)
            .Where(other => ConstructorOf(other) is { } itsConstructor && AreSame(itsConstructor, constructor))
            .ToList();
        var rows = metadata.GetCustomAttributes(carrier)
            .Where(row => AreSame(module.ResolveMethod(metadata.GetCustomAttribute(row).Constructor, default), constructor))
            .ToList();
        return rows.Count == written.Count ? rows[written.IndexOf(attribute)] : null;
    }

    /// <summary>
    /// True for two objects of one constructor. The type system hands out a new object for a
    /// constructor of a class it did not read at every lookup.
    /// </summary>
    private static bool AreSame(IMethod one, IMethod other) =>
        one.DeclaringType.ReflectionName == other.DeclaringType.ReflectionName
        && one.Parameters.Select(parameter => parameter.Type.ReflectionName)
            .SequenceEqual(other.Parameters.Select(parameter => parameter.Type.ReflectionName));

    // --- The carrier --------------------------------------------------------------

    /// <summary>What carries the attributes of <paramref name="section"/> in the metadata, or nil.</summary>
    private static EntityHandle CarrierOf(AttributeSection section, MetadataReader metadata)
    {
        var target = section.AttributeTarget;
        switch (section.Parent)
        {
            case SyntaxTree:
                return target == "module" ? EntityHandle.ModuleDefinition : EntityHandle.AssemblyDefinition;
            case ParameterDeclaration parameter:
                return CarrierOf(parameter, target, metadata);
            case TypeParameterDeclaration parameter:
                return CarrierOf(parameter, metadata);
            case { } declaration:
                var symbol = SymbolOf(declaration);
                return target switch
                {
                    null or "" => symbol?.MetadataToken ?? default,
                    "return" => ParameterRow(MethodOf(symbol), 0, metadata),
                    "param" when MethodOf(symbol) is { } accessor =>
                        ParameterRow(accessor, accessor.Parameters.Count, metadata),
                    // A field-like event's accessor and field, and the property of an accessor
                    // written as a method.
                    "method" when symbol is IEvent @event => @event.AddAccessor?.MetadataToken ?? default,
                    "field" when symbol is IEvent @event => FieldNamed(@event.DeclaringTypeDefinition, @event.Name),
                    "property" when symbol is IMethod accessor => accessor.AccessorOwner?.MetadataToken ?? default,
                    _ => default,
                };
            default:
                return default;
        }
    }

    private static EntityHandle CarrierOf(ParameterDeclaration parameter, string target, MetadataReader metadata)
    {
        var symbol = SymbolOf(parameter.Parent);
        // A record's positional parameter carries the attributes of the property it declares and
        // of that property's field.
        if (target is "property" or "field")
        {
            var record = symbol as ITypeDefinition;
            return target == "field"
                ? FieldNamed(record, $"<{parameter.Name}>k__BackingField")
                : record?.Properties.FirstOrDefault(property => property.Name == parameter.Name)?.MetadataToken ?? default;
        }

        var method = MethodOf(symbol);
        // The receiver of an extension block is no parameter of a method written there.
        if (parameter.Parent is ExtensionDeclaration || method is null)
            return default;
        var position = parameter.Parent.Children.OfType<ParameterDeclaration>().TakeWhile(other => other != parameter).Count();
        return ParameterRow(method, position + 1, metadata);
    }

    private static EntityHandle CarrierOf(TypeParameterDeclaration parameter, MetadataReader metadata)
    {
        var handles = SymbolOf(parameter.Parent)?.MetadataToken switch
        {
            { IsNil: false, Kind: HandleKind.TypeDefinition } type =>
                metadata.GetTypeDefinition((TypeDefinitionHandle)type).GetGenericParameters(),
            { IsNil: false, Kind: HandleKind.MethodDefinition } method =>
                metadata.GetMethodDefinition((MethodDefinitionHandle)method).GetGenericParameters(),
            _ => default,
        };
        // A nested type's rows, and a local function's, begin with the type parameters of what is
        // around it, which its declaration does not write.
        var fromTheEnd = parameter.Parent.Children.OfType<TypeParameterDeclaration>().SkipWhile(other => other != parameter).Count();
        return fromTheEnd <= handles.Count ? handles[handles.Count - fromTheEnd] : default(EntityHandle);
    }

    /// <summary>What <paramref name="declaration"/> declares, a lambda's method included.</summary>
    private static IEntity SymbolOf(AstNode declaration) =>
        declaration.GetSymbol() as IEntity ?? declaration.Annotation<ILFunction>()?.Method;

    /// <summary>
    /// The method whose parameters a declaration writes: its own, a delegate's Invoke, or the
    /// accessor an indexer's parameters are read from. A record's positional parameters are met
    /// here while they still stand on its constructor.
    /// </summary>
    private static IMethod MethodOf(IEntity symbol) => symbol switch
    {
        IMethod method => method,
        IProperty property => property.Getter ?? property.Setter,
        ITypeDefinition { Kind: TypeKind.Delegate } type => type.GetDelegateInvokeMethod(),
        _ => null,
    };

    /// <summary>The row of a method's parameter by its position from 1, or of its return value at 0.</summary>
    private static EntityHandle ParameterRow(IMethod method, int position, MetadataReader metadata)
    {
        if (method?.MetadataToken is not { IsNil: false, Kind: HandleKind.MethodDefinition } token)
            return default;
        foreach (var handle in metadata.GetMethodDefinition((MethodDefinitionHandle)token).GetParameters())
        {
            if (metadata.GetParameter(handle).SequenceNumber == position)
                return handle;
        }
        return default;
    }

    private static EntityHandle FieldNamed(ITypeDefinition type, string name) =>
        type?.Fields.FirstOrDefault(field => field.Name == name)?.MetadataToken ?? default;

    /// <summary>An attribute with the arguments read here, for the decompiler to write.</summary>
    private sealed class ReadAttribute(IMethod constructor, CustomAttributeValue<IType> value) : IAttribute
    {
        public IType AttributeType => constructor.DeclaringType;
        public IMethod Constructor => constructor;
        public bool HasDecodeErrors => false;
        public ImmutableArray<CustomAttributeTypedArgument<IType>> FixedArguments => value.FixedArguments;
        public ImmutableArray<CustomAttributeNamedArgument<IType>> NamedArguments => value.NamedArguments;
    }
}
