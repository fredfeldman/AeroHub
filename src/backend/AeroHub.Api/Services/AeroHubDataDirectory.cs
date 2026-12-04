namespace AeroHub.Api.Services;

/// <summary>
/// Where AeroHub keeps its settings and SQLite store. Defaults to the per-user
/// <c>%LOCALAPPDATA%\AeroHub\data\store</c> so data survives reinstalls and is not tied
/// to the install or build folder; <c>Storage:DataDirectory</c> overrides it.
/// </summary>
public sealed record AeroHubDataDirectory(string Path)
{
    public const string ConfigurationKey = "Storage:DataDirectory";

    private static readonly string[] LegacyFileNames =
    [
        "aerohub.db",
        "aerohub.db-wal",
        "aerohub.db-shm",
        "settings.json",
        "settings.json.backup",
    ];

    public static AeroHubDataDirectory Resolve(IConfiguration configuration, ILogger? logger = null)
    {
        var configured = configuration[ConfigurationKey];

        if (!string.IsNullOrWhiteSpace(configured))
        {
            var configuredPath = System.IO.Path.GetFullPath(configured);
            Directory.CreateDirectory(configuredPath);
            return new AeroHubDataDirectory(configuredPath);
        }

        var path = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AeroHub",
            "data",
            "store");

        Directory.CreateDirectory(path);
        CopyLegacyDataIfNeeded(path, logger);
        return new AeroHubDataDirectory(path);
    }

    /// <summary>
    /// Earlier builds stored data next to the executable. On first run with the new
    /// location, copy (never move) those files across so nothing is lost.
    /// </summary>
    private static void CopyLegacyDataIfNeeded(string path, ILogger? logger)
    {
        var legacyPath = System.IO.Path.Combine(AppContext.BaseDirectory, "data", "store");

        if (string.Equals(System.IO.Path.GetFullPath(legacyPath), System.IO.Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)
            || !Directory.Exists(legacyPath)
            || LegacyFileNames.Any(name => File.Exists(System.IO.Path.Combine(path, name))))
        {
            return;
        }

        foreach (var name in LegacyFileNames)
        {
            var source = System.IO.Path.Combine(legacyPath, name);

            if (File.Exists(source))
            {
                File.Copy(source, System.IO.Path.Combine(path, name));
            }
        }

        logger?.LogInformation("Copied AeroHub data from legacy folder {LegacyPath} to {DataPath}.", legacyPath, path);
    }
}
