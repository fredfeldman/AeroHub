using AeroHub.Contracts;
using AeroHub.Core;
using AeroHub.Decoders.Acars;

namespace AeroHub.Infrastructure.Imports;

/// <summary>
/// Output from external decoders (dumphfdl, dumpvdl2, SATCOM). ACARS payloads go through the
/// ACARS parser; CPDLC, ADS-C and proprietary payloads are preserved as placeholder messages
/// with datalink/SATCOM details, and ADS-C positions also update aircraft tracks.
/// </summary>
public sealed class ExternalDecoderImportMapper(
    IMessageBus messageBus,
    IClock clock,
    IAcarsMessageParser acarsMessageParser,
    IAircraftTrackStore aircraftTrackStore,
    IMessageSequence messageSequence,
    string sourceApp,
    string adapterName = "FileNdjsonImportManager",
    int? duplicateWindow = null,
    TimeSpan? duplicateMaxAge = null) : IImportRecordMapper<ExternalDecoderRecord>
{
    // An import run remembers every payload. A decoder that runs for days remembers at most
    // duplicateWindow payloads, each for at most duplicateMaxAge, so memory stays bounded and
    // a payload repeated later (a ground station's periodic squitter on a quiet channel, say)
    // is a new message, not a duplicate.
    private readonly Dictionary<string, DateTimeOffset> _seenPayloads = new(StringComparer.Ordinal);
    private readonly Queue<(string Payload, DateTimeOffset SeenAtUtc)> _payloadOrder = new();

    public const string DuplicateRecordCode = "IMPORT_DUPLICATE_RECORD";

    public string RecordLabel => "External decoder record";

    public async ValueTask<ImportOutcome> MapAsync(ExternalDecoderRecord? record, ImportRecordContext context, CancellationToken cancellationToken)
    {
        if (record?.Payload is not { Length: > 0 } payload)
        {
            return ImportOutcome.Reject("IMPORT_SCHEMA_MISMATCH", "External decoder record is missing payload and was quarantined.");
        }

        if (record.IsValid == false)
        {
            return ImportOutcome.Reject("IMPORT_LINK_VALIDATION_FAILED", "External decoder record reported failed link validation and was quarantined.");
        }

        // The same aircraft, message number and block ID with the same text is a retransmission
        // (or the same frame heard twice). The text alone is not: many aircraft send identical
        // canned reports and empty-text labels, and each of those is a real message. Uplinks
        // carry no message number, so the block ID is what tells a repeated acknowledgement
        // to the same aircraft apart from a retransmitted one.
        if (!RememberPayload($"{record.AircraftIdentifier}|{record.MessageReference}|{record.BlockId}|{payload}"))
        {
            return ImportOutcome.Reject(DuplicateRecordCode, "External decoder record duplicated an earlier message from the same aircraft and was quarantined.");
        }

        var domain = context.Source.Domain;
        var sequence = messageSequence.Next();
        var receivedAtUtc = clock.UtcNow;
        var provenance = new IngestionProvenance(
            IngestionPath.ExternalProcess,
            context.ImportId,
            context.Source.Name,
            record.SourceApp ?? sourceApp,
            record.SourceFormat ?? context.Source.SourceFormat,
            adapterName,
            "0.3.0",
            record.OriginalTimestampUtc,
            receivedAtUtc,
            context.RawReference);

        var kind = record.Kind ?? AviationMessageKind.Acars;
        var message = kind == AviationMessageKind.Acars
            ? acarsMessageParser.Parse(new AcarsParserInput(
                payload,
                sequence,
                receivedAtUtc,
                provenance,
                record.FrequencyMHz,
                record.Transport ?? domain.ToUpperInvariant(),
                // Decoders report the registration or address next to the payload.
                string.IsNullOrWhiteSpace(record.AircraftIdentifier) ? null : record.AircraftIdentifier,
                string.IsNullOrWhiteSpace(record.Label) ? null : record.Label))
            : CreatePlaceholderMessage(sequence, receivedAtUtc, kind, payload, record, provenance, domain);

        if (kind == AviationMessageKind.AdsC)
        {
            UpsertAdsCTrack(record, provenance, receivedAtUtc, payload, domain);
        }

        await messageBus.PublishAsync(message, cancellationToken);
        return ImportOutcome.Accept($"Imported {kind} record from {sourceApp}.");
    }

    private bool RememberPayload(string payload)
    {
        var now = clock.UtcNow;

        if (duplicateMaxAge is { } maxAge)
        {
            // Forget payloads remembered too long ago. A key re-remembered since is in the
            // queue twice; only its newest entry may remove it.
            while (_payloadOrder.TryPeek(out var oldest) && now - oldest.SeenAtUtc > maxAge)
            {
                _payloadOrder.Dequeue();
                ForgetIfUnchanged(oldest);
            }
        }

        if (_seenPayloads.ContainsKey(payload))
        {
            return false;
        }

        _seenPayloads[payload] = now;

        if (duplicateWindow is not null || duplicateMaxAge is not null)
        {
            _payloadOrder.Enqueue((payload, now));

            while (duplicateWindow is { } window && _payloadOrder.Count > window)
            {
                ForgetIfUnchanged(_payloadOrder.Dequeue());
            }
        }

        return true;
    }

    private void ForgetIfUnchanged((string Payload, DateTimeOffset SeenAtUtc) entry)
    {
        if (_seenPayloads.TryGetValue(entry.Payload, out var seenAtUtc) && seenAtUtc == entry.SeenAtUtc)
        {
            _seenPayloads.Remove(entry.Payload);
        }
    }

    private static NormalizedAviationMessage CreatePlaceholderMessage(
        long sequence,
        DateTimeOffset receivedAtUtc,
        AviationMessageKind kind,
        string payload,
        ExternalDecoderRecord record,
        IngestionProvenance provenance,
        string domain)
    {
        var datalink = CreateDatalinkDetails(kind, payload, record, domain);

        return new NormalizedAviationMessage(
            $"{provenance.SourceId}-{kind.ToString().ToLowerInvariant()}-{sequence}",
            sequence,
            receivedAtUtc,
            kind,
            BuildSummary(record, domain, kind, datalink),
            null,
            null,
            record.Transport ?? domain.ToUpperInvariant(),
            record.FrequencyMHz,
            ParserConfidence.Observed,
            provenance,
            payload,
            [new AviationWarning("EXTERNAL_PAYLOAD_PLACEHOLDER", "Payload preserved for a future structured application parser.", "Info")],
            datalink,
            CreateSatcomMetadata(record, domain));
    }

    private static string BuildSummary(ExternalDecoderRecord record, string domain, AviationMessageKind kind, DatalinkMessageDetails datalink)
    {
        var reference = datalink.MessageReference is null ? string.Empty : $" {datalink.MessageReference}";
        return $"{record.Transport ?? domain.ToUpperInvariant()} {kind}{reference} {datalink.Category} from {record.SourceApp ?? "external decoder"}";
    }

    private static DatalinkMessageDetails CreateDatalinkDetails(AviationMessageKind kind, string payload, ExternalDecoderRecord record, string domain)
    {
        return new DatalinkMessageDetails(
            kind.ToString(),
            record.Direction ?? "unknown",
            record.MessageReference ?? ExtractMessageReference(kind, payload),
            record.AcknowledgementState,
            ClassifyDatalinkCategory(kind, payload, domain),
            record.AircraftIdentifier ?? ExtractAircraftIdentifier(payload),
            record.Latitude,
            record.Longitude,
            record.AltitudeFeet,
            payload);
    }

    private static SatcomTransportMetadata? CreateSatcomMetadata(ExternalDecoderRecord record, string domain)
    {
        if (!string.Equals(record.Transport, "SATCOM", StringComparison.OrdinalIgnoreCase) && !string.Equals(domain, "satcom", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return new SatcomTransportMetadata(
            record.Satellite,
            record.Channel,
            record.Bearer,
            record.GroundEndpoint,
            record.ReassemblyState ?? "unknown");
    }

    private static string? ExtractMessageReference(AviationMessageKind kind, string payload)
    {
        var tokens = payload.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        return kind switch
        {
            AviationMessageKind.Cpdlc => tokens.FirstOrDefault(token => token.StartsWith("UM", StringComparison.OrdinalIgnoreCase) || token.StartsWith("DM", StringComparison.OrdinalIgnoreCase)),
            AviationMessageKind.AdsC => tokens.Contains("PERIODIC", StringComparer.OrdinalIgnoreCase) ? "ADS-C-PERIODIC" : null,
            _ => null
        };
    }

    private static string ClassifyDatalinkCategory(AviationMessageKind kind, string payload, string domain)
    {
        return kind switch
        {
            AviationMessageKind.Cpdlc when payload.Contains("MAINTAIN", StringComparison.OrdinalIgnoreCase) => "CPDLC clearance/instruction",
            AviationMessageKind.Cpdlc => "CPDLC preserved payload",
            AviationMessageKind.AdsC when payload.Contains("PERIODIC", StringComparison.OrdinalIgnoreCase) => "ADS-C periodic report",
            AviationMessageKind.AdsC => "ADS-C preserved report",
            AviationMessageKind.Satcom => "Unknown/proprietary SATCOM",
            _ => $"{domain.ToUpperInvariant()} preserved payload"
        };
    }

    private void UpsertAdsCTrack(ExternalDecoderRecord record, IngestionProvenance provenance, DateTimeOffset receivedAtUtc, string payload, string domain)
    {
        var aircraftIdentifier = record.AircraftIdentifier ?? ExtractAircraftIdentifier(payload);

        if (aircraftIdentifier is null || !ImportRules.IsValidCoordinate(record.Latitude, record.Longitude))
        {
            return;
        }

        aircraftTrackStore.Upsert(new AircraftTrackSnapshot(
            aircraftIdentifier,
            receivedAtUtc,
            record.Latitude,
            record.Longitude,
            record.AltitudeFeet,
            provenance.SourceId,
            ParserConfidence.Observed,
            aircraftIdentifier,
            null,
            null,
            $"ADS-C over {record.Transport ?? domain.ToUpperInvariant()}",
            $"adsc-{aircraftIdentifier}",
            false,
            provenance));
    }

    private static string? ExtractAircraftIdentifier(string payload)
    {
        return payload.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(token => token.StartsWith('N') && token.Length is >= 3 and <= 6);
    }
}
