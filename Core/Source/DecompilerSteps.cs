using ICSharpCode.Decompiler.CSharp;

namespace ILens;

/// <summary>
/// The steps ILens adds to every decompiler it builds, after the decompiler's own. Two write a
/// declaration as its C# source would, where the decompiler writes it otherwise:
/// <see cref="SlotModifiers"/> writes a member that overrides nothing without <c>override</c>,
/// <c>virtual sealed</c> or <c>abstract virtual</c>, and a class's explicit interface
/// implementation without <c>protected virtual</c>, and <see cref="ExtensionBlockConditions"/> writes a C# 14 extension block's conditions with
/// the block's own type parameters. <see cref="DecompileFailures"/> shortens the report the
/// decompiler writes into a member it could not decompile to the error's type and message.
/// </summary>
internal static class DecompilerSteps
{
    /// <summary><paramref name="decompiler"/>, with ILens's steps after its own.</summary>
    public static CSharpDecompiler AddTo(CSharpDecompiler decompiler)
    {
        decompiler.AstTransforms.Add(SlotModifiers.Step);
        decompiler.AstTransforms.Add(ExtensionBlockConditions.Step);
        decompiler.AstTransforms.Add(new DecompileFailures(decompiler));
        return decompiler;
    }
}
