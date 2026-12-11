using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.CSharp.Syntax;
using ICSharpCode.Decompiler.CSharp.Transforms;
using ICSharpCode.Decompiler.TypeSystem;

namespace ILens;

/// <summary>
/// A step of every decompiler ILens builds, which writes a member that overrides nothing
/// without <c>override</c>, as C# writes it: <c>virtual</c>, <c>abstract</c> alone, or no word
/// for a sealed member and a struct's (<see cref="Overriding.IsNewVirtual"/>). The decompiler
/// writes <c>override</c> for every virtual member without the new-slot flag, and the F#
/// compiler sets that flag on no member, so an F# class's abstract member with a default reads
/// <c>public override int Span => 1;</c> in a class that derives from System.Object alone.
/// Whether a member overrides is <see cref="Overriding.Of"/>'s answer in the decompiler's type
/// system, which holds the base classes other assemblies define; where it does not hold every
/// one, the word stays. Outside an assembly the F# compiler wrote and an interface,
/// <see cref="Overriding.Of"/> reads the flags as the decompiler does, so the step changes
/// nothing there.
/// </summary>
/// <remarks>
/// Library behavior, read in ICSharpCode.Decompiler 11.2.0.10050: TypeSystemAstBuilder's
/// GetMemberModifiers writes <c>override</c> from IsOverride, which reads the flags alone, and
/// <c>virtual</c> only where IsVirtual holds, which needs the new-slot flag; ConvertMethod writes
/// no constraints on the type parameters of a method it reads as an override, and this step does
/// not add them. The case: Decompile_WritesAnFSharpSlotAsCSharpDoes in FSharpOverrideTests.
/// </remarks>
internal sealed class SlotModifiers : IAstTransform
{
    public static readonly SlotModifiers Step = new();

    public void Run(AstNode rootNode, TransformContext context)
    {
        foreach (var declaration in Members(rootNode))
        {
            if (!declaration.HasModifier(Modifiers.Override)
                || declaration.GetSymbol() is not IMember member
                || Overriding.Of(member))
                continue;
            declaration.Modifiers &= ~(Modifiers.Override | Modifiers.Sealed);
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
