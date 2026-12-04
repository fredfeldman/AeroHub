using AeroHub.Contracts;

namespace AeroHub.Decoders.Acars;

public sealed record AcarsParserInput(
    string RawPayload,
    long Sequence,
    DateTimeOffset ReceivedAtUtc,
    IngestionProvenance Provenance,
    double? FrequencyMHz,
    string Transport,
    // The aircraft the transport already identified (a decoder's registration or address);
    // used when the payload text names none.
    string? KnownAircraftIdentifier = null);