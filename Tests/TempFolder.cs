namespace Tests;

/// <summary>
/// The system's temp folder with the links in its path resolved. ILens names a file by its path
/// with links resolved, and refuses a path that is neither an allowed folder as given nor as
/// resolved. On macOS the temp folder lies under /var, a link to /private/var, so a test that
/// compares such a path, or asks for the folder a linked root points to, makes its folders here.
/// </summary>
internal static class TempFolder
{
    public static string Path { get; } = Resolve(System.IO.Path.GetTempPath());

    private static string Resolve(string path)
    {
        var full = System.IO.Path.GetFullPath(path);
        var root = System.IO.Path.GetPathRoot(full)!;
        var built = root;
        foreach (var part in full[root.Length..].Split(
                     [System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            built = System.IO.Path.Combine(built, part);
            // A link's target can lie under links of its own, so it is resolved again.
            if (Directory.ResolveLinkTarget(built, returnFinalTarget: true) is { } target)
                built = Resolve(target.FullName);
        }
        return built;
    }
}
