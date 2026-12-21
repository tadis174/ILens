using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.CSharp.Syntax;
using ICSharpCode.Decompiler.CSharp.Transforms;
using ICSharpCode.Decompiler.TypeSystem;

namespace ILens;

/// <summary>
/// A step of every decompiler ILens builds, which writes a member's slot as C# writes it. A
/// member that overrides nothing loses <c>override</c>, <c>sealed</c> and <c>virtual</c> and is
/// written <c>virtual</c>, <c>abstract</c> alone, or with no word for a sealed member and a
/// struct's (<see cref="Overriding.IsNewVirtual"/>). The decompiler writes <c>override</c> for
/// every virtual member without the new-slot flag, and for a method whose base member it does not
/// find <c>virtual</c> in its place: <c>virtual sealed</c> for a sealed one and
/// <c>abstract virtual</c> for an abstract one. The F# compiler sets that flag on no member, so an
/// F# class's abstract member with a default reads <c>public override int Span => 1;</c> in a
/// class that derives from System.Object alone, and the C++/CLI compiler writes the Dispose() it
/// makes of a destructor without it. Whether a member
/// overrides is <see cref="Overriding.Of"/>'s answer in the decompiler's type system, which holds
/// the base classes other assemblies define; where it does not hold every one, the word stays.
/// Outside an assembly the F# or the C++/CLI compiler wrote and an interface,
/// <see cref="Overriding.Of"/> reads the flags as the decompiler does, so the step changes
/// nothing there.
/// <para>A class's or struct's explicit implementation of an interface member keeps
/// <c>static</c> and <c>abstract</c> alone, as C# writes it. The F# compiler writes it private,
/// virtual and not sealed, which the decompiler writes <c>protected virtual</c>: it writes
/// <c>virtual</c> by ILSpy's <c>IsVirtual</c>, and <c>protected</c> in place of private on every
/// private virtual member, since C# allows no private virtual member; the explicit implementation
/// is the one case where C# writes no accessibility at all.</para>
/// </summary>
/// <remarks>
/// Library behavior, read in ICSharpCode.Decompiler 11.2.0.10050: TypeSystemAstBuilder's
/// GetMemberModifiers writes <c>override</c> from IsOverride, which reads the flags alone, and
/// <c>virtual</c> only where IsVirtual holds, which needs the new-slot flag, and writes no
/// accessibility for an explicit implementation; CSharpDecompiler.DoDecompile of a method takes
/// <c>override</c> off a virtual member without the new-slot flag whose base member it does not
/// find and writes <c>virtual</c> in its place, unless the class is sealed, keeping
/// <c>sealed</c> and <c>abstract</c>, while a property or event keeps <c>override</c>, and
/// FixPrivateVirtualMemberModifiers writes <c>protected</c> in place of <c>private</c> on a
/// class's private member that is virtual, abstract or an override; ConvertMethod writes no
/// constraints on the type parameters of a method it reads as an override, and this step does
/// not add them. The cases: Decompile_WritesAnFSharpSlotAsCSharpDoes,
/// Decompile_WritesAnFSharpExplicitImplementationAsCSharpDoes and
/// Decompile_WritesAnFSharpImplementationThatIsNotANewSlotWithoutSealed in FSharpOverrideTests,
/// and TheDisposeOfADestructor_IsWrittenAsTheMethodItIntroduces in GlobalFunctionTests.
/// </remarks>
internal sealed class SlotModifiers : IAstTransform
{
    public static readonly SlotModifiers Step = new();

    private const Modifiers Slot = Modifiers.Override | Modifiers.Sealed | Modifiers.Virtual;

    private const Modifiers Access = Modifiers.Private | Modifiers.Protected | Modifiers.Internal | Modifiers.Public;

    public void Run(AstNode rootNode, TransformContext context)
    {
        foreach (var declaration in Members(rootNode))
        {
            if (declaration.GetSymbol() is not IMember member)
                continue;
            if (member.IsExplicitInterfaceImplementation && member.DeclaringTypeDefinition is { Kind: not TypeKind.Interface })
            {
                declaration.Modifiers &= ~(Slot | Access);
                continue;
            }
            // An interface's member C# writes sealed is one with a body that no class can replace,
            // so sealed or virtual without override is taken off a class's or struct's member only.
            var slotWords = member.DeclaringTypeDefinition is { Kind: not TypeKind.Interface }
                ? Slot
                : Modifiers.Override;
            if ((declaration.Modifiers & slotWords) == 0 || Overriding.Of(member))
                continue;
            declaration.Modifiers &= ~Slot;
            if (Overriding.IsNewVirtual(member))
                declaration.Modifiers |= Modifiers.Virtual;
        }
    }

    /// <summary>
    /// The members declared in <paramref name="node"/>, through its namespaces and types; the
    /// members' bodies are not walked.
    /// </summary>
    private static IEnumerable<EntityDeclaration> Members(AstNode node)
    {
        foreach (var child in node.Children)
        {
            if (child is NamespaceDeclaration or TypeDeclaration)
            {
                foreach (var nested in Members(child))
                    yield return nested;
            }
            else if (child is EntityDeclaration member)
            {
                yield return member;
            }
        }
    }
}
