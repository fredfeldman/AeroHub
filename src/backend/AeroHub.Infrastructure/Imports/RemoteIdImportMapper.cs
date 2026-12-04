using System.Globalization;
using AeroHub.Contracts;
using AeroHub.Core;

namespace AeroHub.Infrastructure.Imports;

/// <summary>
/// Remote ID drone observations: every observation is retained, and those with a position
/// also update the drone's aircraft track (identifier <c>RID:{uasId}</c>).
/// </summary>
public sealed class RemoteIdImportMapper(
    IClock clock,
    IAircraftTrackStore aircraftTrackStore,
    IRemoteIdObservationStore? remoteIdObservationStore) : IImportRecordMapper<RemoteIdDroneImportRecord>
{
    private const double MetersPerSecondToKnots = 1.943844;
    private readonly HashSet<string> _seenObservationIds = new(StringComparer.OrdinalIgnoreCase);

    // One mapper per import run. An observation without its own id is named by line number,
    // so the run id keeps line 1 of today's upload apart from line 1 of yesterday's.
    private readonly string _runId = Guid.NewGuid().ToString("N")[..12];

    public string RecordLabel => "Remote ID record";

    public ValueTask<ImportOutcome> MapAsync(RemoteIdDroneImportRecord? record, ImportRecordContext context, CancellationToken cancellationToken)
    {
        return ValueTask.FromResult(Map(record, context));
    }

    private ImportOutcome Map(RemoteIdDroneImportRecord? record, ImportRecordContext context)
    {
        if (record is null)
        {
            return ImportOutcome.Reject("IMPORT_SCHEMA_MISMATCH", "Remote ID record could not be parsed and was quarantined.");
        }

        var uasId = string.IsNullOrWhiteSpace(record.UasId) ? record.SerialNumber : record.UasId;

        // A Location/Vector message can arrive before the drone's Basic ID, so a record with a
        // message type is kept even without a UAS identity; one with neither says nothing.
        if (string.IsNullOrWhiteSpace(uasId) && string.IsNullOrWhiteSpace(record.MessageType))
        {
            return ImportOutcome.Reject("IMPORT_SCHEMA_MISMATCH", "Remote ID record has neither a UAS identity nor a message type and was quarantined.");
        }

        uasId = string.IsNullOrWhiteSpace(uasId) ? null : uasId.Trim();
        var uasLabel = uasId ?? "unknown UAS";
        var messageType = string.IsNullOrWhiteSpace(record.MessageType) ? "Unknown" : record.MessageType.Trim();

        // A source's own observation id is scoped by its receiver, so the same file uploaded
        // again is recognised. Without one, the line number and this run's id name it, so line 1
        // of today's upload stays apart from line 1 of yesterday's.
        var sourceObservationId = string.IsNullOrWhiteSpace(record.ObservationId) ? null : record.ObservationId.Trim();
        var observationId = sourceObservationId is null
            ? $"{_runId}-{context.LineNumber.ToString(CultureInfo.InvariantCulture)}"
            : $"{record.ReceiverId ?? record.SourceApp ?? context.ImportId}:{sourceObservationId}";

        if (!_seenObservationIds.Add(observationId))
        {
            return ImportOutcome.Reject("IMPORT_DUPLICATE_RECORD", $"Remote ID observation {observationId} duplicated an earlier record in the same import run and was quarantined.");
        }

        var hasPosition = record.Latitude.HasValue || record.Longitude.HasValue;
        var receivedAtUtc = clock.UtcNow;

        if (ImportRules.IsTooFarInFuture(record.OriginalTimestampUtc, receivedAtUtc))
        {
            return ImportRules.RejectFutureTimestamp($"Remote ID observation for {uasLabel}", record.OriginalTimestampUtc);
        }

        var timestampAge = record.OriginalTimestampUtc is { } originalTimestampUtc
            ? receivedAtUtc - originalTimestampUtc
            : (TimeSpan?)null;

        if (record.SeenSeconds is < 0 or > 120
            || timestampAge > TimeSpan.FromSeconds(120)
            || timestampAge < TimeSpan.FromSeconds(-30))
        {
            return ImportOutcome.Reject("IMPORT_REMOTE_ID_STALE", $"Remote ID observation for {uasLabel} is stale or has an invalid clock age and was quarantined.");
        }

        if (hasPosition && !ImportRules.IsValidCoordinate(record.Latitude, record.Longitude))
        {
            return ImportOutcome.Reject("IMPORT_REMOTE_ID_INVALID_POSITION", $"Remote ID observation for {uasLabel} has invalid coordinates and was quarantined.");
        }

        var updatedAtUtc = record.OriginalTimestampUtc?.ToUniversalTime()
            ?? receivedAtUtc - ReportedAge.FromSeconds(record.SeenSeconds);
        var operationType = string.IsNullOrWhiteSpace(record.OperationType) ? null : record.OperationType.Trim();
        var serialNumber = string.IsNullOrWhiteSpace(record.SerialNumber) ? null : record.SerialNumber.Trim();
        var provenance = new IngestionProvenance(
            IngestionPath.ImportedDecodedData,
            context.ImportId,
            context.Source.Name,
            record.SourceApp ?? "remote-id-receiver",
            record.SourceFormat ?? context.Source.SourceFormat,
            "FileNdjsonImportManager",
            "0.2.0",
            record.OriginalTimestampUtc,
            receivedAtUtc,
            context.RawReference);

        var observation = CreateObservation(record, context, uasId, $"{context.ImportId}:{observationId}", messageType, operationType, receivedAtUtc, provenance);

        if (remoteIdObservationStore is not null && !remoteIdObservationStore.Add(observation))
        {
            return ImportOutcome.Reject("IMPORT_DUPLICATE_RECORD", $"Remote ID observation {observationId} was already retained and was not added again.");
        }

        if (!hasPosition)
        {
            return ImportOutcome.Accept($"Retained Remote ID {messageType} observation for {uasLabel}; no position was supplied.");
        }

        if (uasId is null)
        {
            return ImportOutcome.Accept($"Retained uncorrelated Remote ID {messageType} position observation.");
        }

        var track = CreateTrack(record, context, uasId, serialNumber, messageType, operationType, updatedAtUtc, provenance);

        return aircraftTrackStore.Upsert(track)
            ? ImportOutcome.Accept($"Imported Remote ID {messageType} observation for {uasId}.")
            : ImportOutcome.AcceptWithWarning("IMPORT_OUT_OF_ORDER", $"Remote ID observation for {uasId} was retained, but its position did not replace the newer current track.");
    }

    private static RemoteIdObservation CreateObservation(
        RemoteIdDroneImportRecord record,
        ImportRecordContext context,
        string? uasId,
        string observationId,
        string messageType,
        string? operationType,
        DateTimeOffset receivedAtUtc,
        IngestionProvenance provenance) => new(
            observationId,
            uasId,
            record.UasIdType,
            record.UaType,
            record.OperatorId,
            record.OperatorIdType,
            operationType,
            record.OperationTypeSource,
            messageType,
            record.OriginalTimestampUtc,
            receivedAtUtc,
            record.Latitude,
            record.Longitude,
            record.AltitudeBarometricMeters,
            record.AltitudeGeodeticMeters,
            record.HeightAboveGroundMeters,
            record.AltitudeReference,
            record.SpeedMetersPerSecond,
            record.DirectionDegrees,
            record.VerticalSpeedMetersPerSecond,
            record.HorizontalAccuracyMeters,
            record.VerticalAccuracyMeters,
            record.SpeedAccuracyMetersPerSecond,
            record.DirectionAccuracyDegrees,
            record.OperatorLatitude,
            record.OperatorLongitude,
            record.AreaCount,
            record.AreaRadiusMeters,
            record.AreaCeilingMeters,
            record.AreaFloorMeters,
            record.SelfIdText,
            record.AuthenticationStatus,
            record.AuthenticationVerifiedBySource,
            record.Radio,
            record.Rssi,
            record.Channel,
            record.ReceiverId,
            record.SourceMac,
            record.ValidationStatus,
            record.ValidationWarnings ?? [],
            record.RawPayload,
            context.RawReference,
            provenance);

    private static AircraftTrackSnapshot CreateTrack(
        RemoteIdDroneImportRecord record,
        ImportRecordContext context,
        string uasId,
        string? serialNumber,
        string messageType,
        string? operationType,
        DateTimeOffset updatedAtUtc,
        IngestionProvenance provenance) => new(
            $"RID:{uasId}",
            updatedAtUtc,
            record.Latitude,
            record.Longitude,
            null,
            context.ImportId,
            ParserConfidence.Observed,
            null,
            record.SpeedMetersPerSecond * MetersPerSecondToKnots,
            record.DirectionDegrees,
            "Remote ID drone",
            $"rid-{uasId}",
            false,
            provenance,
            AircraftType: "Remote ID UAS",
            OperatorName: null,
            RemoteIdSerialNumber: serialNumber,
            RemoteIdOperatorId: string.IsNullOrWhiteSpace(record.OperatorId) ? null : record.OperatorId.Trim(),
            RemoteIdOperationType: operationType,
            RemoteIdUasIdType: record.UasIdType,
            RemoteIdUaType: record.UaType,
            RemoteIdOperatorIdType: record.OperatorIdType,
            RemoteIdOperationTypeSource: record.OperationTypeSource,
            RemoteIdMessageType: messageType,
            RemoteIdAltitudeGeodeticMeters: record.AltitudeGeodeticMeters,
            RemoteIdHeightAboveGroundMeters: record.HeightAboveGroundMeters,
            RemoteIdAltitudeBarometricMeters: record.AltitudeBarometricMeters,
            RemoteIdAltitudeReference: record.AltitudeReference,
            RemoteIdVerticalSpeedMetersPerSecond: record.VerticalSpeedMetersPerSecond,
            RemoteIdHorizontalAccuracyMeters: record.HorizontalAccuracyMeters,
            RemoteIdVerticalAccuracyMeters: record.VerticalAccuracyMeters,
            RemoteIdSpeedAccuracyMetersPerSecond: record.SpeedAccuracyMetersPerSecond,
            RemoteIdDirectionAccuracyDegrees: record.DirectionAccuracyDegrees,
            RemoteIdBroadcastAtUtc: record.OriginalTimestampUtc,
            RemoteIdRadio: record.Radio,
            RemoteIdSourceMac: record.SourceMac,
            RemoteIdChannel: record.Channel,
            RemoteIdRssi: record.Rssi,
            RemoteIdReceiverId: record.ReceiverId);
}
