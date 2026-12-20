namespace AeroHub.Contracts;

public sealed record ExternalDecoderProcessSnapshot(
    string Id,
    string Name,
    SourceState State,
    string ExecutableName,
    string? DetectedVersion,
    int RestartCount,
    int RestartLimit,
    DateTimeOffset? LastStartedAtUtc,
    DateTimeOffset? LastStoppedAtUtc,
    string? LastError,
    // True for decoders AeroHub can launch itself (acarsdec, dumphfdl, dumpvdl2).
    bool CanLaunch = false,
    string? ExecutablePath = null,
    string? Arguments = null,
    int? ProcessId = null,
    long LinesRead = 0,
    long MessagesPublished = 0,
    long FramesWithoutMessages = 0,
    DateTimeOffset? LastOutputAtUtc = null);

public sealed record ExternalDecoderStartRequest(
    string? ExecutablePath = null,
    string? Arguments = null);
