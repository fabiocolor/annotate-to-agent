namespace AnnotateToAgent;

internal static class AppPaths
{
    internal static string Root => Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "AnnotateToAgent");
}

internal sealed class DeliveryException(string message, bool refused = false) : Exception(message)
{
    /// <summary>The receiver answered and said no, so retrying the same request will not help.</summary>
    internal bool Refused { get; } = refused;
}
