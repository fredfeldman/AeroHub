namespace AeroHub.Infrastructure;

/// <summary>Input rules shared by the record stores.</summary>
public static class StorageRules
{
    public const int MinimumRetentionDays = 1;
    public const int MaximumRetentionDays = 3650;

    /// <summary>Cutoff for a retention window, clamped so huge or negative inputs can't throw.</summary>
    public static DateTimeOffset RetentionCutoff(DateTimeOffset utcNow, int retentionDays)
    {
        return utcNow.AddDays(-Math.Clamp(retentionDays, MinimumRetentionDays, MaximumRetentionDays));
    }

    /// <summary>
    /// Turns an operator-supplied export name into a single safe folder name. Separators
    /// and invalid characters are removed, and "." / ".." (which would resolve to the
    /// exports folder or the live store folder) fall back to "snapshot".
    /// </summary>
    public static string SafeExportName(string? exportName)
    {
        var safeName = string.Join("-", (exportName ?? string.Empty).Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries)).Trim();

        return string.IsNullOrWhiteSpace(safeName) || safeName.Trim('.').Length == 0
            ? "snapshot"
            : safeName;
    }
}
