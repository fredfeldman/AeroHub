namespace AeroHub.Contracts;

/// <summary>
/// What another program on this computer decoded since its last batch: ACARS messages from any
/// link, and aircraft positions it already worked out from them.
/// </summary>
public sealed record LiveDecoderBatch(
    string? SourceApp,
    string? SourceName,
    IReadOnlyList<LiveDecoderMessage?>? Messages = null,
    IReadOnlyList<LiveDecoderPosition?>? Positions = null);

/// <param name="Transport">The link it came over, such as "VDL2", "HFDL" or "VHF ACARS".</param>
public sealed record LiveDecoderMessage(
    DateTimeOffset? HeardAtUtc,
    string? Transport,
    double? FrequencyMHz,
    string? Registration,
    string? Label,
    string? BlockId,
    string? MessageNumber,
    string? Direction,
    string? Text);

/// <param name="IcaoAddress">Six hex digits. Without it the registration, then the flight, identifies the aircraft.</param>
/// <param name="AtUtc">When the aircraft was there, which may be well before it was heard.</param>
/// <param name="Report">What gave the position, such as "ADS-C".</param>
/// <param name="IsApproximate">True for a position too coarse to replace a precise one, such as VDL2 link management's tenth of a degree.</param>
public sealed record LiveDecoderPosition(
    DateTimeOffset? AtUtc,
    string? Transport,
    string? Report,
    string? IcaoAddress,
    string? Registration,
    string? Flight,
    double? Latitude,
    double? Longitude,
    double? AltitudeFeet,
    bool IsApproximate = false);

/// <param name="SkippedPositions">Valid, but no newer or no better than what the track already has.</param>
/// <param name="Problems">Why records were rejected; the first few.</param>
public sealed record LiveDecoderBatchResult(
    int AcceptedMessages,
    int DuplicateMessages,
    int AcceptedPositions,
    int SkippedPositions,
    int RejectedRecords,
    IReadOnlyList<string> Problems);
