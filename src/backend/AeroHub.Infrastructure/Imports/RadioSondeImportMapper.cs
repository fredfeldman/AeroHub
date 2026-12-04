using AeroHub.Contracts;
using AeroHub.Core;

namespace AeroHub.Infrastructure.Imports;

/// <summary>Radiosonde telemetry frames: become sonde tracks; CRC failures are quarantined.</summary>
public sealed class RadioSondeImportMapper(IClock clock, ISondeTrackStore sondeTrackStore) : IImportRecordMapper<RadioSondeImportRecord>
{
    private readonly HashSet<string> _seenFrames = new(StringComparer.OrdinalIgnoreCase);

    public string RecordLabel => "Radiosonde import record";

    public ValueTask<ImportOutcome> MapAsync(RadioSondeImportRecord? record, ImportRecordContext context, CancellationToken cancellationToken)
    {
        return ValueTask.FromResult(Map(record, context));
    }

    private ImportOutcome Map(RadioSondeImportRecord? record, ImportRecordContext context)
    {
        if (string.IsNullOrWhiteSpace(record?.Serial))
        {
            return ImportOutcome.Reject("IMPORT_SCHEMA_MISMATCH", "Radiosonde import record is missing a serial number and was quarantined.");
        }

        var serial = record.Serial.Trim();

        // Frames are told apart by their frame number, or by their time when a decoder doesn't
        // report one; a frame with neither can't be recognised as a repeat, so it is kept.
        var frameKey = record.FrameSequence is { } number ? $"n{number}"
            : record.OriginalTimestampUtc is { } time ? $"t{time.UtcTicks}"
            : null;

        if (frameKey is not null && !_seenFrames.Add($"{serial}:{frameKey}"))
        {
            var frame = record.FrameSequence is { } sequence ? $"frame {sequence}" : $"frame at {record.OriginalTimestampUtc:O}";
            return ImportOutcome.Reject("IMPORT_DUPLICATE_RECORD", $"Radiosonde {serial} {frame} duplicated an earlier record in the same import run and was quarantined.");
        }

        if (!ImportRules.IsValidCoordinate(record.Lat, record.Lon))
        {
            return ImportOutcome.Reject("IMPORT_RADIOSONDE_INVALID_POSITION", $"Radiosonde {serial} has invalid coordinates and was quarantined.");
        }

        var receivedAtUtc = clock.UtcNow;

        if (ImportRules.IsTooFarInFuture(record.OriginalTimestampUtc, receivedAtUtc))
        {
            return ImportRules.RejectFutureTimestamp($"Radiosonde {serial}", record.OriginalTimestampUtc);
        }

        if (record.CrcValid == false)
        {
            return ImportOutcome.Reject("IMPORT_RADIOSONDE_CRC_INVALID", $"Radiosonde {serial} frame failed CRC and was quarantined.");
        }

        var track = new SondeTelemetrySnapshot(
            serial,
            record.OriginalTimestampUtc?.ToUniversalTime() ?? receivedAtUtc,
            record.Lat,
            record.Lon,
            record.AltitudeMeters,
            context.ImportId,
            ParserConfidence.Observed,
            string.IsNullOrWhiteSpace(record.SondeType) ? null : record.SondeType.Trim(),
            record.AscentRateMetersPerSecond,
            record.TemperatureCelsius,
            record.HumidityPercent,
            record.PressureHpa,
            "Imported radiosonde telemetry",
            $"radiosonde-{serial}",
            false,
            new IngestionProvenance(
                IngestionPath.ImportedDecodedData,
                context.ImportId,
                context.Source.Name,
                record.SourceApp ?? "rs41mod",
                record.SourceFormat ?? context.Source.SourceFormat,
                "FileNdjsonImportManager",
                "0.2.0",
                record.OriginalTimestampUtc,
                receivedAtUtc,
                context.RawReference),
            FrameSequence: record.FrameSequence,
            CrcValid: true,
            BurstKill: record.BurstKill ?? false,
            BatteryVoltage: record.BatteryVoltage,
            FrequencyMHz: record.FrequencyMHz,
            Rssi: record.Rssi);

        return sondeTrackStore.Upsert(track)
            ? ImportOutcome.Accept($"Imported radiosonde {serial}.")
            : ImportOutcome.Reject("IMPORT_OUT_OF_ORDER", $"Radiosonde {serial} update was older than the current track and was quarantined.");
    }
}
