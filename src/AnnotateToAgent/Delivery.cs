namespace AnnotateToAgent;

internal static class AppPaths
{
    internal static string Root => Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "AnnotateToAgent");
}

internal sealed class DeliveryException(string message) : Exception(message);
