/// <summary>
/// Holds navigation data for the compile-time navigation source generator.
/// </summary>
internal static class NavigationData
{
    /// <summary>
    /// Declares the application routes as (Title, Icon, Route) entries.
    /// </summary>
    internal static (string Title, string Icon, string Route)[] Pages =>
    [
        ("Workspace", "⌂", "/")
    ];
}
