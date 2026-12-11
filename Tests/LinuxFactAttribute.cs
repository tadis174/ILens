namespace Tests;

/// <summary>
/// A test that needs what only Linux has among the systems the suite runs on, such as two folders
/// whose names differ only in case, which the default file systems of Windows and macOS do not
/// hold. Elsewhere it is reported as skipped, with the reason it was given.
/// </summary>
public sealed class LinuxFactAttribute : FactAttribute
{
    public LinuxFactAttribute(string needs)
    {
        if (!OperatingSystem.IsLinux())
            Skip = $"Needs Linux: {needs}";
    }
}
