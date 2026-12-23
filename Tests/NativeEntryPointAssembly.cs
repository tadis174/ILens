using System.Reflection.PortableExecutable;

namespace Tests;

/// <summary>
/// Writes a copy of the SearchText fixture with a native entry point, which a mixed-mode C++/CLI
/// assembly such as the .NET Framework's System.Data.dll has: its CLI header carries the flag
/// that the entry point is native, and the field that would otherwise hold the entry point's
/// method token holds the address of native code, 0x2000. The copy keeps its other flags, the
/// one that it holds IL alone among them, which a mixed-mode assembly does not set. ICSharpCode.Decompiler cannot
/// decompile an async method that returns a task in such an assembly, so the copy's
/// SearchText.Shapes.InAsyncMethod is a member the decompiler fails on, with a
/// BadImageFormatException.
/// </summary>
/// <remarks>
/// The failure, as read in ICSharpCode.Decompiler 11.3.0.10298: AsyncAwaitDecompiler asks for
/// every async method that is not async void whether the assembly's entry point calls it, and
/// reads the entry point field as a method row whatever the flag says, so that a native address
/// names a row past the end of the method table. A version that reads the flag decompiles the
/// method, and the tests of DecompileFailureTests then fail rather than pass unseen.
/// </remarks>
internal static class NativeEntryPointAssembly
{
    /// <summary>The flag of the CLI header that marks the entry point as native code.</summary>
    private const int NativeEntryPointFlag = 0x10;

    /// <summary>Write the copy to a new file in the test output and return its path.</summary>
    public static string Write()
    {
        var source = Path.Combine(AppContext.BaseDirectory, "SearchText.dll");
        var path = Path.Combine(AppContext.BaseDirectory, $"NativeEntryPoint_{Guid.NewGuid():N}.dll");
        var image = File.ReadAllBytes(source);
        int header;
        using (var pe = new PEReader(new MemoryStream(image)))
            header = pe.PEHeaders.CorHeaderStartOffset;

        // The CLI header holds its size, the runtime version and the metadata directory, 16
        // bytes, then the flags and the entry point, four bytes each.
        var flags = BitConverter.ToInt32(image, header + 16);
        BitConverter.GetBytes(flags | NativeEntryPointFlag).CopyTo(image, header + 16);
        BitConverter.GetBytes(0x2000).CopyTo(image, header + 20);
        File.WriteAllBytes(path, image);
        return path;
    }

    /// <summary>Best-effort cleanup, as <see cref="BurstShapedAssembly.TryDelete"/> describes.</summary>
    public static void TryDelete(string path) => BurstShapedAssembly.TryDelete(path);
}
