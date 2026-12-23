using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.CSharp.Transforms;

namespace ILens;

/// <summary>
/// The steps ILens adds to every decompiler it builds. <see cref="AttributeArguments"/> writes the
/// arguments of an attribute the decompiler gave up on, before the decompiler's own steps and
/// again before the one that collects the using directives, since a step between them writes
/// attributes anew. The others run after the decompiler's own. Two write a
/// declaration as its C# source would, where the decompiler writes it otherwise:
/// <see cref="SlotModifiers"/> writes a member that overrides nothing without <c>override</c>,
/// <c>virtual sealed</c> or <c>abstract virtual</c>, and a class's explicit interface
/// implementation without <c>protected virtual</c>, and <see cref="ExtensionBlockConditions"/> writes a C# 14 extension block's conditions with
/// the block's own type parameters. <see cref="DecompileFailures"/> shortens the report the
/// decompiler writes into a member it could not decompile to the error's type and message.
/// </summary>
internal static class DecompilerSteps
{
    /// <summary><paramref name="decompiler"/>, with ILens's steps added to its own.</summary>
    public static CSharpDecompiler AddTo(CSharpDecompiler decompiler)
    {
        var arguments = new AttributeArguments();
        var usings = decompiler.AstTransforms.ToList().FindIndex(transform => transform is IntroduceUsingDeclarations);
        if (usings < 0)
            throw new InvalidOperationException(
                "ILSpy no longer collects the using directives in a transform of its own, so an " +
                "attribute's arguments cannot be written with the types' short names.");
        decompiler.AstTransforms.Insert(usings, arguments);
        decompiler.AstTransforms.Insert(0, arguments);
        decompiler.AstTransforms.Add(SlotModifiers.Step);
        decompiler.AstTransforms.Add(ExtensionBlockConditions.Step);
        decompiler.AstTransforms.Add(new DecompileFailures(decompiler));
        return decompiler;
    }
}
