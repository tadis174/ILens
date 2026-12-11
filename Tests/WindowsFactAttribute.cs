namespace Tests;

/// <summary>
/// A test that reads what only Windows has, such as the .NET Framework's folder or a folder's
/// access rules. Elsewhere it is reported as skipped, with the reason it was given.
/// </summary>
public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute(string needs)
    {
        if (!OperatingSystem.IsWindows())
            Skip = $"Needs Windows: {needs}";
    }
}
