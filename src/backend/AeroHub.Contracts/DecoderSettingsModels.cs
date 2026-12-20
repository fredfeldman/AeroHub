using System.Text.Json.Serialization;

namespace AeroHub.Contracts;

public sealed record WefaxDecoderSettings(
    bool IsInverted = false,
    double SlantCorrection = 0.0,
    int Ioc = 576,
    int LineRateRpm = 120);

public sealed record Dump1090Settings(
    string? Host = null,
    int Port = 8080,
    string JsonPath = "/data/aircraft.json",
    int PollIntervalSeconds = 5,
    bool AutoConnect = false);

public sealed record RemoteIdFeedSettings(
    string? BaseUrl = null,
    string SnapshotPath = "/api/detections",
    string EventsPath = "/events",
    bool AutoConnect = false);

/// <summary>A StratoTrace sonde feed: StratoTrace serves decoded radiosondes over HTTP.</summary>
public sealed record SondeFeedSettings(
    string? BaseUrl = null,
    bool AutoConnect = false);

public sealed record FeederSettings(
    string FeederId,
    string Host,
    int Port,
    string StationId,
    bool AutoStart = false);

/// <summary>
/// How to launch an external decoder (acarsdec, dumphfdl, dumpvdl2). Arguments are the decoder's own
/// device and frequency options; AeroHub adds its JSON output option itself.
/// </summary>
public sealed record ExternalDecoderSettings(
    string ProcessId,
    string ExecutablePath,
    string Arguments,
    bool AutoStart = false);

public sealed record HardwareSourceSettings(
    string SourceId,
    double? FrequencyMHz,
    double? SampleRateHz,
    double? GainDb,
    bool AgcEnabled,
    string? Host = null,
    int? Port = null);

public sealed record LocalFrequencyProfileSetting(
    string Id,
    string Name,
    double FrequencyMHz,
    IReadOnlyList<string> Tags);

public sealed record DecoderSettings(
    WefaxDecoderSettings Wefax,
    Dump1090Settings Dump1090,
    IReadOnlyList<FeederSettings> Feeders,
    IReadOnlyList<HardwareSourceSettings> HardwareSources,
    IReadOnlyList<LocalFrequencyProfileSetting> FrequencyProfiles,
    int StaleTrackTimeoutMinutes = 15,
    string MinimumConfidenceFilter = "Unknown",
    IReadOnlyList<ExternalDecoderSettings>? ExternalDecoders = null,
    RemoteIdFeedSettings? RemoteIdFeed = null,
    SondeFeedSettings? SondeFeed = null)
{
    public DecoderSettings() : this(
        Wefax: new WefaxDecoderSettings(),
        Dump1090: new Dump1090Settings(),
        Feeders:
        [
            new FeederSettings("sbs-server", "127.0.0.1", 30003, "AEROHUB", false),
            new FeederSettings("sbs-outbound", "127.0.0.1", 30008, "AEROHUB", false)
        ],
        HardwareSources:
        [
            new HardwareSourceSettings("file-audio-iq", 136.800, 48000, 0.0, false),
            new HardwareSourceSettings("rtl-tcp-local", 1090.000, 2400000, 24.0, true)
        ],
        FrequencyProfiles:
        [
            new LocalFrequencyProfileSetting("local-acars-136800", "Local ACARS 136.800 MHz", 136.800, ["vhf-acars", "local-profile"]),
            new LocalFrequencyProfileSetting("local-acars-136975", "Local ACARS 136.975 MHz", 136.975, ["vhf-acars", "local-profile"]),
            new LocalFrequencyProfileSetting("local-acars-136650", "Local ACARS 136.650 MHz", 136.650, ["vhf-acars", "local-profile"])
        ],
        StaleTrackTimeoutMinutes: 15,
        MinimumConfidenceFilter: "Unknown",
        RemoteIdFeed: new RemoteIdFeedSettings(),
        SondeFeed: new SondeFeedSettings())
    {
    }
}
