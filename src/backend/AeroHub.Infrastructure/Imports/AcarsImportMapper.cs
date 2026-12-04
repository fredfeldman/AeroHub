using AeroHub.Contracts;
using AeroHub.Core;
using AeroHub.Decoders.Acars;

namespace AeroHub.Infrastructure.Imports;

/// <summary>Decoded ACARS records: parsed with the ACARS parser and published as messages.</summary>
public sealed class AcarsImportMapper(
    IMessageBus messageBus,
    IClock clock,
    IAcarsMessageParser acarsMessageParser,
    IMessageSequence messageSequence) : IImportRecordMapper<DecodedImportRecord>
{
    private readonly HashSet<string> _seenPayloads = new(StringComparer.Ordinal);
    private DateTimeOffset? _previousOriginalTimestampUtc;

    public string RecordLabel => "Decoded-data import record";

    public async ValueTask<ImportOutcome> MapAsync(DecodedImportRecord? record, ImportRecordContext context, CancellationToken cancellationToken)
    {
        if (record?.RawPayload is not { Length: > 0 })
        {
            return ImportOutcome.Reject("IMPORT_SCHEMA_MISMATCH", "Decoded-data import record is missing rawPayload and was quarantined.");
        }

        if (!_seenPayloads.Add(record.RawPayload))
        {
            return ImportOutcome.Reject("IMPORT_DUPLICATE_RECORD", "Decoded-data import record duplicated an earlier raw payload and was quarantined.");
        }

        var receivedAtUtc = clock.UtcNow;

        if (ImportRules.IsTooFarInFuture(record.OriginalTimestampUtc, receivedAtUtc))
        {
            return ImportRules.RejectFutureTimestamp("ACARS record", record.OriginalTimestampUtc);
        }

        if (record.OriginalTimestampUtc is not null && _previousOriginalTimestampUtc is not null && record.OriginalTimestampUtc < _previousOriginalTimestampUtc)
        {
            return ImportOutcome.Reject("IMPORT_OUT_OF_ORDER", "Decoded-data import record timestamp moved backward and was quarantined.");
        }

        if (record.Kind is not null && record.Kind != AviationMessageKind.Acars)
        {
            return ImportOutcome.Reject("IMPORT_UNSUPPORTED_KIND", $"Decoded-data import kind '{record.Kind}' is not supported by the starter importer.", "Info");
        }

        // Only records that are actually accepted move the ordering watermark.
        _previousOriginalTimestampUtc = record.OriginalTimestampUtc ?? _previousOriginalTimestampUtc;

        var message = acarsMessageParser.Parse(new AcarsParserInput(
            record.RawPayload,
            messageSequence.Next(),
            receivedAtUtc,
            new IngestionProvenance(
                IngestionPath.ImportedDecodedData,
                context.ImportId,
                context.Source.Name,
                record.SourceApp,
                record.SourceFormat ?? context.Source.SourceFormat,
                "FileNdjsonImportManager",
                "0.1.0",
                record.OriginalTimestampUtc,
                receivedAtUtc,
                context.RawReference),
            record.FrequencyMHz,
            record.Transport ?? "Imported ACARS"));

        await messageBus.PublishAsync(message, cancellationToken);
        return ImportOutcome.Accept($"Imported ACARS record {context.RawReference}.");
    }
}
