namespace AeroHub.Api.Services;

/// <summary>
/// ASP.NET Core takes the content root (where <c>appsettings.json</c> and <c>wwwroot</c> are
/// read from) from the current directory. A packaged AeroHub started from anywhere else, such
/// as a post-install launch or a shell in another folder, would then run without its
/// configuration (including the <c>AllowedHosts</c> lock-down) and serve no UI. When the
/// current directory doesn't hold the app's settings but the executable's folder does, use
/// the executable's folder instead. <c>dotnet run</c> from the project folder is unaffected.
/// </summary>
public static class AeroHubContentRoot
{
    public const string SettingsFileName = "appsettings.json";

    public static string? Resolve() => Resolve(Directory.GetCurrentDirectory(), AppContext.BaseDirectory);

    public static string? Resolve(string currentDirectory, string baseDirectory)
    {
        if (File.Exists(Path.Combine(currentDirectory, SettingsFileName)))
        {
            return null;
        }

        return File.Exists(Path.Combine(baseDirectory, SettingsFileName)) ? baseDirectory : null;
    }
}
