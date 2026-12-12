using System.Text.Json;
using System.Text.Json.Serialization;
using AeroHub.Contracts;
using AeroHub.Core;

namespace AeroHub.Infrastructure;

public sealed class JsonSettingsStore : ISettingsStore
{
    private readonly object _gate = new();
    private readonly string _primaryPath;
    private readonly string _backupPath;
    private readonly JsonSerializerOptions _jsonOptions;
    private DecoderSettings _settings;

    public event EventHandler<DecoderSettings>? SettingsChanged;

    public JsonSettingsStore()
        : this(Path.Combine(AppContext.BaseDirectory, "data", "store"))
    {
    }

    public JsonSettingsStore(string rootPath)
    {
        Directory.CreateDirectory(rootPath);
        _primaryPath = Path.Combine(rootPath, "settings.json");
        _backupPath = Path.Combine(rootPath, "settings.json.backup");

        _jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = true
        };
        _jsonOptions.Converters.Add(new JsonStringEnumConverter());

        _settings = LoadWithFallback();
    }

    public DecoderSettings GetSettings()
    {
        lock (_gate)
        {
            return _settings;
        }
    }

    public DecoderSettings UpdateSettings(DecoderSettings settings) => UpdateSettings(_ => settings);

    public DecoderSettings UpdateSettings(Func<DecoderSettings, DecoderSettings> update)
    {
        DecoderSettings saved;

        lock (_gate)
        {
            saved = SanitizeSettings(update(_settings));
            SaveToDisk(saved);
            _settings = saved;
        }

        SettingsChanged?.Invoke(this, saved);
        return saved;
    }

    private DecoderSettings LoadWithFallback()
    {
        if (File.Exists(_primaryPath))
        {
            try
            {
                var content = File.ReadAllText(_primaryPath);
                var loaded = JsonSerializer.Deserialize<DecoderSettings>(content, _jsonOptions);
                if (loaded is not null)
                {
                    var sanitized = SanitizeSettings(loaded);
                    File.Copy(_primaryPath, _backupPath, overwrite: true);
                    return sanitized;
                }
            }
            catch
            {
                // Primary file corrupt, try backup
            }
        }

        if (File.Exists(_backupPath))
        {
            try
            {
                var content = File.ReadAllText(_backupPath);
                var loaded = JsonSerializer.Deserialize<DecoderSettings>(content, _jsonOptions);
                if (loaded is not null)
                {
                    var sanitized = SanitizeSettings(loaded);
                    File.Copy(_backupPath, _primaryPath, overwrite: true);
                    return sanitized;
                }
            }
            catch
            {
                // Backup also corrupt
            }
        }

        var defaults = new DecoderSettings();
        SaveToDisk(defaults);
        return defaults;
    }

    private void SaveToDisk(DecoderSettings settings)
    {
        var json = JsonSerializer.Serialize(settings, _jsonOptions);
        File.WriteAllText(_primaryPath, json);
        File.Copy(_primaryPath, _backupPath, overwrite: true);
    }

    /// <summary>
    /// Fills in missing sections and drops list entries the services can't use (null, or no
    /// id). Applied on save and on load, so a bad PUT can't stop the next start and a file
    /// that already holds one is repaired.
    /// </summary>
    private static DecoderSettings SanitizeSettings(DecoderSettings input)
    {
        var defaults = new DecoderSettings();
        var wefax = input.Wefax ?? defaults.Wefax;

        return new DecoderSettings(
            Wefax: double.IsFinite(wefax.SlantCorrection) ? wefax : wefax with { SlantCorrection = 0 },
            Dump1090: input.Dump1090 is { } dump1090
                ? dump1090 with { JsonPath = string.IsNullOrWhiteSpace(dump1090.JsonPath) ? defaults.Dump1090.JsonPath : dump1090.JsonPath }
                : defaults.Dump1090,
            Feeders: Usable(input.Feeders ?? defaults.Feeders, feeder => feeder.FeederId),
            HardwareSources: Usable(input.HardwareSources ?? defaults.HardwareSources, source => source.SourceId),
            FrequencyProfiles: Usable(input.FrequencyProfiles ?? defaults.FrequencyProfiles, profile => profile.Id)
                .Where(profile => !string.IsNullOrWhiteSpace(profile.Name) && double.IsFinite(profile.FrequencyMHz))
                .Select(profile => profile.Tags is null ? profile with { Tags = [] } : profile with { Tags = [.. profile.Tags.Where(tag => tag is not null)] })
                .ToArray(),
            StaleTrackTimeoutMinutes: input.StaleTrackTimeoutMinutes > 0 ? input.StaleTrackTimeoutMinutes : 15,
            MinimumConfidenceFilter: string.IsNullOrWhiteSpace(input.MinimumConfidenceFilter) ? "Unknown" : input.MinimumConfidenceFilter,
            ExternalDecoders: Usable(input.ExternalDecoders ?? [], decoder => decoder.ProcessId)
                .Select(decoder => decoder with { ExecutablePath = decoder.ExecutablePath ?? string.Empty, Arguments = decoder.Arguments ?? string.Empty })
                .ToArray(),
            RemoteIdFeed: SanitizeRemoteIdFeed(input.RemoteIdFeed, defaults.RemoteIdFeed ?? new RemoteIdFeedSettings()),
            SondeFeed: SanitizeSondeFeed(input.SondeFeed)
        );
    }

    /// <summary>Non-null entries with an id, one per id (the last wins).</summary>
    private static T[] Usable<T>(IEnumerable<T?> entries, Func<T, string?> id)
        where T : class =>
        entries
            .OfType<T>()
            .Where(entry => !string.IsNullOrWhiteSpace(id(entry)))
            .GroupBy(entry => id(entry)!, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.Last())
            .ToArray();

    private static SondeFeedSettings SanitizeSondeFeed(SondeFeedSettings? settings)
    {
        settings ??= new SondeFeedSettings();
        var baseUrl = string.IsNullOrWhiteSpace(settings.BaseUrl) ? null : settings.BaseUrl.Trim().TrimEnd('/');
        var validBaseUrl = baseUrl is not null
            && Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https"
            && string.IsNullOrEmpty(uri.UserInfo)
            && string.IsNullOrEmpty(uri.Query)
            && string.IsNullOrEmpty(uri.Fragment)
            // The feed refuses an IP address outside this computer and the private LAN.
            && (!System.Net.IPAddress.TryParse(uri.Host, out var address) || DroneAwareLanHttpHandlerFactory.IsPermittedAddress(address, allowLoopback: true));

        return new SondeFeedSettings(validBaseUrl ? baseUrl : null, settings.AutoConnect && validBaseUrl);
    }

    private static RemoteIdFeedSettings SanitizeRemoteIdFeed(RemoteIdFeedSettings? settings, RemoteIdFeedSettings defaults)
    {
        settings ??= defaults;
        var baseUrl = string.IsNullOrWhiteSpace(settings.BaseUrl) ? null : settings.BaseUrl.Trim().TrimEnd('/');
        var validBaseUrl = baseUrl is not null
            && Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https"
            && string.IsNullOrEmpty(uri.UserInfo)
            && string.IsNullOrEmpty(uri.Query)
            && string.IsNullOrEmpty(uri.Fragment)
            // The feed refuses an IP address outside the private LAN; don't save one to reconnect to.
            && (!System.Net.IPAddress.TryParse(uri.Host, out var address) || DroneAwareLanHttpHandlerFactory.IsPermittedAddress(address));

        return settings with
        {
            BaseUrl = validBaseUrl ? baseUrl : null,
            SnapshotPath = NormalizePath(settings.SnapshotPath, defaults.SnapshotPath),
            EventsPath = NormalizePath(settings.EventsPath, defaults.EventsPath),
            AutoConnect = settings.AutoConnect && validBaseUrl
        };
    }

    private static string NormalizePath(string? path, string fallback)
    {
        var normalized = string.IsNullOrWhiteSpace(path) ? fallback : path.Trim();
        if (normalized.Contains('\\')
            || normalized.Contains('\r')
            || normalized.Contains('\n')
            || normalized.StartsWith("//", StringComparison.Ordinal))
        {
            return fallback;
        }

        return normalized.StartsWith('/') ? normalized : $"/{normalized}";
    }
}
