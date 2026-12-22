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
    string? KnownAircraftIdentifier = null,
    // The label the decoder framed (acarsdec reports it apart from the text). It is trusted
    // when the payload starts with it, so labels such as "_d" that aren't two letters or
    // digits are still recognized.
    string? KnownLabel = null);