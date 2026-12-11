using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Tests;

/// <summary>
/// Writes copies of test fixtures whose code holds what no compiler writes, and what a tool that
/// guards an assembly against decompiling can write: an opcode no version of .NET defines, 0x24,
/// written over a method's first instruction, a nop, and a call whose token names member
/// reference row 0xFFFF, which the file does not hold, written over the token of the call that
/// follows a method's first instruction, an ldtoken. Each copy lies in the test output beside the
/// assemblies its source references, as <see cref="BrokenBodyAssembly.CutCopy"/> writes its copy,
/// and each change checks that the code it changes is what it expects.
/// </summary>
internal static class UndecodableCodeAssembly
{
    /// <summary>
    /// Copy <paramref name="source"/> with the undefined opcode over the first byte of the code of
    /// each of <paramref name="methods"/>, methods of <paramref name="typeName"/>, a nested one
    /// written Outer+Inner, whose code begins with a nop, and return the copy's path.
    /// </summary>
    public static string UndefinedOpcodeCopy(string source, string typeName, params string[] methods) =>
        Copy(source, "Opcode", image =>
        {
            foreach (var method in methods)
            {
                var code = CodeOf(image, typeName, method);
                if (image[code] != 0x00)
                    throw new InvalidOperationException(
                        $"The code of {typeName}.{method} does not begin with a nop: {image[code]:x2}.");
                image[code] = 0x24;
            }
        });

    /// <summary>
    /// Copy <paramref name="source"/> with the call after the first instruction of
    /// <paramref name="method"/>, an ldtoken, naming member reference row 0xFFFF, and return the
    /// copy's path.
    /// </summary>
    public static string MissingRowCopy(string source, string typeName, string method) =>
        Copy(source, "Row", image =>
        {
            var code = CodeOf(image, typeName, method);
            if (image[code] != 0xD0 || image[code + 5] != 0x28)
                throw new InvalidOperationException(
                    $"The code of {typeName}.{method} does not begin with an ldtoken and a call.");
            // A token is little-endian: the row in its three low bytes, the table, 0x0A for a
            // member reference, in its high byte.
            image[code + 6] = 0xFF;
            image[code + 7] = 0xFF;
            image[code + 8] = 0x00;
            image[code + 9] = 0x0A;
        });

    /// <summary>Best-effort cleanup, as <see cref="BurstShapedAssembly.TryDelete"/> describes.</summary>
    public static void TryDelete(string path) => BurstShapedAssembly.TryDelete(path);

    private static string Copy(string source, string kind, Action<byte[]> change)
    {
        var path = Path.Combine(AppContext.BaseDirectory,
            $"{Path.GetFileNameWithoutExtension(source)}_{kind}_{Guid.NewGuid():N}.dll");
        var image = File.ReadAllBytes(source);
        change(image);
        File.WriteAllBytes(path, image);
        return path;
    }

    /// <summary>
    /// Where the code of the method begins in the file: after its header, which is one byte where
    /// it is tiny, tagged 10, and otherwise as many words as the high four bits of its second byte
    /// say.
    /// </summary>
    private static int CodeOf(byte[] image, string typeName, string methodName)
    {
        using var pe = new PEReader(new MemoryStream(image));
        var metadata = pe.GetMetadataReader();
        var body = metadata.MethodDefinitions
            .Select(metadata.GetMethodDefinition)
            .Single(method => metadata.GetString(method.Name) == methodName
                && FullName(metadata, metadata.GetTypeDefinition(method.GetDeclaringType())) == typeName);
        var section = pe.PEHeaders.SectionHeaders[pe.PEHeaders.GetContainingSectionIndex(body.RelativeVirtualAddress)];
        var header = body.RelativeVirtualAddress - section.VirtualAddress + section.PointerToRawData;
        return header + ((image[header] & 3) == 2 ? 1 : 4 * (image[header + 1] >> 4));
    }

    private static string FullName(MetadataReader metadata, TypeDefinition type) =>
        type.GetDeclaringType().IsNil
            ? $"{metadata.GetString(type.Namespace)}.{metadata.GetString(type.Name)}"
            : $"{FullName(metadata, metadata.GetTypeDefinition(type.GetDeclaringType()))}+{metadata.GetString(type.Name)}";
}
