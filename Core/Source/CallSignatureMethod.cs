using System.Reflection;
using System.Reflection.Metadata;
using ICSharpCode.Decompiler.TypeSystem;
using ICSharpCode.Decompiler.TypeSystem.Implementation;

namespace ILens;

/// <summary>
/// A method known from a call's signature alone. An answer names one for a call whose class the
/// decompiler's type system took from another library than the one the call names, which it did
/// not find, where that class declares a method that fits the call: the declaration is another
/// library's, and the library the call names may declare the method otherwise
/// (<see cref="CallRows"/>). It answers as that declaration does where the call names the same, in
/// its name, class and type parameters, and for the types of its parameters and its return, which
/// the type system matched against the call's signature: they keep what the declaration's
/// attributes add to a type, such as <c>dynamic</c> or a tuple's element names, which change no
/// call. Where only a declaration says, it answers as the type system's own method for a call its
/// class does not declare: its parameters have no keyword, name or default, it has no attributes
/// and no row, and it is no accessor. So a parameter it takes by reference is written <c>ref</c>,
/// and the answer ends with the line on why the keyword is not known, as for a call into a library
/// for which no class of another library stands in.
/// </summary>
/// <remarks>
/// Library behavior, read in ICSharpCode.Decompiler 11.2.0.10050: the type system's method for a
/// call its class does not declare, <c>FakeMethod</c>, is internal, and so is
/// <c>SpecializedMethod.Create</c>, so this class answers as <c>FakeMethod</c> does and specializes
/// itself through the public constructor of <c>SpecializedMethod</c>. The cases:
/// Uses_WritesRefForTheCallThroughALibraryNotFound_WhenAnotherLibraryDeclaresTheMethod and
/// UsedBy_WritesRef_WhenARowOfTheMemberNamesALibraryNotFound in ByReferenceUseTests.
/// </remarks>
public sealed class CallSignatureMethod : IMethod
{
    private readonly IMethod _found;

    /// <param name="found">
    /// The method the type system resolved the call to: a declaration of a class of the same name
    /// from another library, or that declaration made for the call's type arguments.
    /// </param>
    public CallSignatureMethod(IMethod found)
    {
        _found = found;
        Parameters = found.Parameters
            .Select(parameter => (IParameter)new DefaultParameter(parameter.Type, ""))
            .ToList();
    }

    /// <summary>The parameters, each of the declaration's type and with no keyword, name or default.</summary>
    public IReadOnlyList<IParameter> Parameters { get; }

    // What the call names and its signature says, which the declaration found says alike.
    public string Name => _found.Name;
    public IType DeclaringType => _found.DeclaringType;
    public ITypeDefinition DeclaringTypeDefinition => _found.DeclaringTypeDefinition;
    public IModule ParentModule => _found.ParentModule;
    public ICompilation Compilation => _found.Compilation;
    public string FullName => _found.FullName;
    public string ReflectionName => _found.ReflectionName;
    public string Namespace => _found.Namespace;
    public IType ReturnType => _found.ReturnType;
    public IReadOnlyList<ITypeParameter> TypeParameters => _found.TypeParameters;
    public IReadOnlyList<IType> TypeArguments => _found.TypeArguments;
    public bool IsStatic => _found.IsStatic;

    // The kind of method, read from the call's name as the type system's method for a call its
    // class does not declare reads it. That method also takes a name such as get_X for an
    // accessor of a property of its own; this one is no accessor, since the declaration's
    // property would bring the declaration's keywords back to code that names an accessor by its
    // property.
    public SymbolKind SymbolKind => Name is ".ctor" or ".cctor" ? SymbolKind.Constructor : SymbolKind.Method;
    public bool IsConstructor => SymbolKind == SymbolKind.Constructor;
    public bool IsDestructor => false;
    public bool IsOperator => false;
    public bool IsAccessor => false;
    public IMember AccessorOwner => null;
    public MethodSemanticsAttributes AccessorKind => default;

    // What only a declaration says, answered as the type system's method for a call its class
    // does not declare answers it.
    public IMember MemberDefinition => this;
    public EntityHandle MetadataToken => default;
    public TypeParameterSubstitution Substitution => TypeParameterSubstitution.Identity;
    public Accessibility Accessibility => Accessibility.Public;
    public bool IsAbstract => false;
    public bool IsSealed => false;
    public bool IsVirtual => false;
    public bool IsOverride => false;
    public bool IsOverridable => false;
    public bool IsExplicitInterfaceImplementation => false;
    public IEnumerable<IMember> ExplicitlyImplementedInterfaceMembers => [];
    public bool IsExtensionMethod => false;
    public bool IsLocalFunction => false;
    public bool IsInitOnly => false;
    public bool HasBody => false;
    public bool ReturnTypeIsRefReadOnly => false;
    public bool ThisIsRefReadOnly => false;
    public IMethod ReducedFrom => null;
    public IEnumerable<IAttribute> GetAttributes() => [];
    public IEnumerable<IAttribute> GetReturnTypeAttributes() => [];
    public bool HasAttribute(KnownAttribute attribute) => false;
    public IAttribute GetAttribute(KnownAttribute attribute) => null;

    /// <summary>True for this object alone, as for the type system's own method for such a call.</summary>
    public bool Equals(IMember obj, TypeVisitor typeNormalization) => ReferenceEquals(this, obj);

    public IMethod Specialize(TypeParameterSubstitution substitution) =>
        TypeParameterSubstitution.Identity.Equals(substitution) ? this : new SpecializedMethod(this, substitution);

    IMember IMember.Specialize(TypeParameterSubstitution substitution) => Specialize(substitution);
}
