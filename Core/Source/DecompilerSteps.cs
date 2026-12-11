using ICSharpCode.Decompiler.CSharp;

namespace ILens;

/// <summary>
/// The steps ILens adds to every decompiler it builds, after the decompiler's own. Each writes a
/// declaration as its C# source would, where the decompiler writes it otherwise:
/// <see cref="SlotModifiers"/> writes a member that overrides nothing without <c>override</c>,
/// and <see cref="ExtensionBlockConditions"/> writes a C# 14 extension block's conditions with
/// the block's own type parameters.
/// </summary>
internal static class DecompilerSteps
{
    /// <summary><paramref name="decompiler"/>, with ILens's steps after its own.</summary>
    public static CSharpDecompiler AddTo(CSharpDecompiler decompiler)
    {
        decompiler.AstTransforms.Add(SlotModifiers.Step);
        decompiler.AstTransforms.Add(ExtensionBlockConditions.Step);
        return decompiler;
    }
}
