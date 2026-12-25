namespace Tests;

/// <summary>
/// The line an answer about who uses a member of another library's type ends with where that
/// library was not read, so that the members code calls in the member's place are not known.
/// </summary>
internal static class RouteLines
{
    public static string NotChecked(string member, string reason = "ILens could not load ExternalLib, Version=1.0.0.0") =>
        $"Not checked: whether code reaches {member} through a base type or an interface; {reason}";
}
