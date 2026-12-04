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
        var uasId = string.IsNullOrWhiteSpace(record?.UasId) ? record?.SerialNumber : record.UasId;

        if (record is null || string.IsNullOrWhiteSpace(uasId))
        {
            return ImportOutcome.Reject("IMPORT_SCHEMA_MISMATCH", "Remote ID record is missing a UAS ID and was quarantined.");
        }

        uasId = uasId.Trim();
        var messageType = string.IsNullOrWhiteSpace(record.MessageType) ? "Unknown" : record.MessageType.Trim();
        var observationId = string.IsNullOrWhiteSpace(record.ObservationId) ? null : record.ObservationId.Trim();

        if (observationId is not null && !_seenObservationIds.Add(observationId))
        {
            return ImportOutcome.Reject("IMPORT_DUPLICATE_RECORD", $"Remote ID observation {observationId} for {uasId} duplicated an earlier record in the same import run and was quarantined.");
        }

        var hasPosition = record.Latitude.HasValue || record.Longitude.HasValue;

        if (hasPosition && record.SeenSeconds is > 120)
        {
            return ImportOutcome.Reject("IMPORT_REMOTE_ID_STALE", $"Remote ID observation for {uasId} is stale and was quarantined.");
        }

        if (hasPosition && !ImportRules.IsValidCoordinate(record.Latitude, record.Longitude))
        {
            return ImportOutcome.Reject("IMPORT_REMOTE_ID_INVALID_POSITION", $"Remote ID observation for {uasId} has invalid coordinates and was quarantined.");
        }

        var receivedAtUtc = clock.UtcNow;

        if (ImportRules.IsTooFarInFuture(record.OriginalTimestampUtc, receivedAtUtc))
        {
            return ImportRules.RejectFutureTimestamp($"Remote ID observation for {uasId}", record.OriginalTimestampUtc);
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

        remoteIdObservationStore?.Add(CreateObservation(record, context, uasId, observationId, messageType, operationType, receivedAtUtc, provenance, _runId));

        if (!hasPosition)
        {
            return ImportOutcome.Accept($"Retained Remote ID {messageType} observation for {uasId}; no position was supplied.");
        }

        var track = CreateTrack(record, context, uasId, serialNumber, messageType, operationType, updatedAtUtc, provenance);

        return aircraftTrackStore.Upsert(track)
            ? ImportOutcome.Accept($"Imported Remote ID {messageType} observation for {uasId}.")
            : ImportOutcome.AcceptWithWarning("IMPORT_OUT_OF_ORDER", $"Remote ID observation for {uasId} was retained, but its position did not replace the newer current track.");
    }

    private static RemoteIdObservation CreateObservation(
        RemoteIdDroneImportRecord record,
        ImportRecordContext context,
        string uasId,
        string? observationId,
        string messageType,
        string? operationType,
        DateTimeOffset receivedAtUtc,
        IngestionProvenance provenance,
        string runId) => new(
            $"{context.ImportId}:{observationId ?? $"{runId}-{context.LineNumber.ToString(CultureInfo.InvariantCulture)}"}",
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
