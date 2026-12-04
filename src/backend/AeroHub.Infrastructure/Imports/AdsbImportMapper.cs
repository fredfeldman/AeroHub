using AeroHub.Contracts;
using AeroHub.Core;
using AeroHub.Infrastructure.Alerts;

namespace AeroHub.Infrastructure.Imports;

/// <summary>readsb/dump1090 aircraft records: become aircraft tracks, enriched from the registry.</summary>
public sealed class AdsbImportMapper(
    IClock clock,
    IAircraftTrackStore aircraftTrackStore,
    IAircraftRegistryLookup aircraftRegistryLookup) : IImportRecordMapper<AdsbAircraftImportRecord>
{
    private readonly HashSet<string> _seenAircraft = new(StringComparer.OrdinalIgnoreCase);

    public string RecordLabel => "ADS-B import record";

    public ValueTask<ImportOutcome> MapAsync(AdsbAircraftImportRecord? record, ImportRecordContext context, CancellationToken cancellationToken)
    {
        return ValueTask.FromResult(Map(record, context));
    }

    private ImportOutcome Map(AdsbAircraftImportRecord? record, ImportRecordContext context)
    {
        if (record?.Hex is not { Length: 6 } hex)
        {
            return ImportOutcome.Reject("IMPORT_SCHEMA_MISMATCH", "ADS-B import record is missing a six-character hex aircraft address and was quarantined.");
        }

        hex = hex.ToUpperInvariant();

        if (!_seenAircraft.Add(hex))
        {
            return ImportOutcome.Reject("IMPORT_DUPLICATE_RECORD", $"ADS-B aircraft {hex} duplicated an earlier record in the same import run and was quarantined.");
        }

        var seenPositionSeconds = record.SeenPositionSeconds;

        if (seenPositionSeconds is > 900)
        {
            return ImportOutcome.Reject("IMPORT_ADSB_STALE", $"ADS-B aircraft {hex} position is stale and was quarantined.");
        }

        if (!ImportRules.IsValidCoordinate(record.Lat, record.Lon))
        {
            return ImportOutcome.Reject("IMPORT_ADSB_INVALID_POSITION", $"ADS-B aircraft {hex} has invalid coordinates and was quarantined.");
        }

        var receivedAtUtc = clock.UtcNow;

        // A negative "seen" age would date the position in the future; treat it as "just now".
        var updatedAtUtc = receivedAtUtc - TimeSpan.FromSeconds(Math.Max(0, seenPositionSeconds ?? 0));
        aircraftRegistryLookup.TryLookup(hex, out var registryEntry);
        var aircraftType = record.EffectiveAircraftType;
        var registration = record.EffectiveRegistration;
        var track = new AircraftTrackSnapshot(
            hex,
            updatedAtUtc,
            record.Lat,
            record.Lon,
            record.AltitudeFeet,
            context.ImportId,
            ParserConfidence.Observed,
            string.IsNullOrWhiteSpace(record.Flight) ? null : record.Flight.Trim(),
            record.Gs,
            record.Track,
            "Imported ADS-B/readsb",
            $"adsb-{hex}",
            false,
            new IngestionProvenance(
                IngestionPath.ImportedDecodedData,
                context.ImportId,
                context.Source.Name,
                record.SourceApp ?? "readsb",
                record.SourceFormat ?? context.Source.SourceFormat,
                "FileNdjsonImportManager",
                "0.2.0",
                record.OriginalTimestampUtc,
                receivedAtUtc,
                context.RawReference),
            EmitterCategory: string.IsNullOrWhiteSpace(record.Category) ? null : record.Category,
            AircraftType: string.IsNullOrWhiteSpace(aircraftType) ? registryEntry.IcaoTypeCode : aircraftType.Trim(),
            Registration: string.IsNullOrWhiteSpace(registration) ? registryEntry.Registration : registration.Trim(),
            OperatorName: registryEntry.Operator,
            IsMilitary: registryEntry.IsMilitary,
            Squawk: AircraftAlertRules.NormalizeSquawk(record.Squawk),
            Emergency: AircraftAlertRules.NormalizeEmergency(record.Emergency));

        return aircraftTrackStore.Upsert(track)
            ? ImportOutcome.Accept($"Imported ADS-B aircraft {hex}.")
            : ImportOutcome.Reject("IMPORT_OUT_OF_ORDER", $"ADS-B aircraft {hex} update was older than the current track and was quarantined.");
    }
}
