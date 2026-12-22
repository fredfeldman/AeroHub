namespace AeroHub.Contracts;

public sealed record ExternalDecoderRecord(
    string? Payload,
    AviationMessageKind? Kind,
    string? Transport,
    string? SourceApp,
    string? SourceFormat,
    string? SourceVersion,
    string? Station,
    string? Direction,
    bool? IsValid,
    DateTimeOffset? OriginalTimestampUtc,
    double? FrequencyMHz,
    string? AircraftIdentifier = null,
    string? MessageReference = null,
    string? AcknowledgementState = null,
    double? Latitude = null,
    double? Longitude = null,
    double? AltitudeFeet = null,
    string? Satellite = null,
    string? Channel = null,
    string? Bearer = null,
    string? GroundEndpoint = null,
    string? ReassemblyState = null,
    // The ACARS label as the decoder framed it, when it reports one apart from the text
    // (acarsdec does); it may be one the payload's first token couldn't be trusted to show.
    string? Label = null,
    // The ACARS block ID: a retransmission repeats it, the next message doesn't.
    string? BlockId = null);