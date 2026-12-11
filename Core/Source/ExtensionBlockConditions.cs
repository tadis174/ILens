using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.CSharp.Syntax;
using ICSharpCode.Decompiler.CSharp.Transforms;
using ICSharpCode.Decompiler.Semantics;
using ICSharpCode.Decompiler.TypeSystem;

namespace ILens;

/// <summary>
/// A step of every decompiler ILens builds (<see cref="DecompilerSteps"/>), which writes the
/// conditions on a C# 14 extension block's type parameters with the block's own names, as its
/// source writes them:
/// <c>extension&lt;T&gt;(List&lt;T&gt; items) where T : IComparable&lt;T&gt;</c>. The decompiler
/// writes a type parameter that a condition names as the one of the class the compiler groups the
/// block in, whose names no C# can write: <c>where T : IComparable&lt;$T0&gt;</c>. The grouping
/// class's type parameters stand in the order of the block's, so each is written as the block's
/// type parameter of its position, read from the block's own line, since two blocks of one shape
/// share a grouping class under names of their own.
/// </summary>
/// <remarks>
/// Library behavior, read in ICSharpCode.Decompiler 11.2.0.10050: TypeSystemAstBuilder.ConvertExtension
/// writes the receiver through the block's own type parameters and their conditions as the type
/// system reads them; ExtensionInfo makes the block's type parameters on the compiler's marker
/// class, nested in the grouping class, which reads a type parameter its metadata names by
/// position as the grouping class's; and ConvertType marks each type it writes with the type it
/// stands for. The case: DecompileAndSearchCode_WriteABlocksConditionsWithItsOwnTypeParameters
/// in ExtensionBlockTests.
/// </remarks>
internal sealed class ExtensionBlockConditions : IAstTransform
{
    public static readonly ExtensionBlockConditions Step = new();

    public void Run(AstNode rootNode, TransformContext context)
    {
        foreach (var block in Blocks(rootNode))
        {
            var own = block.TypeParameters.Select(parameter => parameter.Name).ToList();
            var named = block.Constraints
                .SelectMany(constraint => constraint.BaseTypes)
                .SelectMany(type => type.DescendantsAndSelf)
                .OfType<SimpleType>();
            foreach (var type in named)
            {
                if (type.GetResolveResult() is TypeResolveResult { Type: ITypeParameter { OwnerType: SymbolKind.TypeDefinition } grouping }
                    && grouping.Index < own.Count)
                    type.Identifier = own[grouping.Index];
            }
        }
    }

    /// <summary>
    /// The extension blocks declared in <paramref name="node"/>, through its namespaces and types,
    /// where a block stands; the members' bodies are not walked.
    /// </summary>
    private static IEnumerable<ExtensionDeclaration> Blocks(AstNode node)
    {
        foreach (var child in node.Children)
        {
            if (child is ExtensionDeclaration block)
                yield return block;
            else if (child is NamespaceDeclaration or TypeDeclaration)
                foreach (var nested in Blocks(child))
                    yield return nested;
        }
    }
}
