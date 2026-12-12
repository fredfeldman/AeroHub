namespace AeroHub.Contracts;

public sealed record SignalSourceSnapshot(
    string Id,
    string Name,
    SourceState State,
    string AdapterName,
    double? FrequencyMHz,
    IReadOnlyList<string> Capabilities);

public sealed record DecodedDataSourceSnapshot(
    string Id,
    string Name,
    SourceState State,
    string AdapterName,
    string SourceFormat,
    long AcceptedRecords,
    long RejectedRecords);

public sealed record DecoderStateSnapshot(
    string Id,
    string Name,
    SourceState State,
    IReadOnlyList<AviationMessageKind> Produces,
    bool RequiresExclusiveSource);

public sealed record ImportStateSnapshot(
    string Id,
    string Name,
    SourceState State,
    string SourceFormat,
    long AcceptedRecords,
    long RejectedRecords,
    string? LastError);

public sealed record AircraftTrackSnapshot(
    string AircraftIdentifier,
    DateTimeOffset UpdatedAtUtc,
    double? Latitude,
    double? Longitude,
    double? AltitudeFeet,
    string SourceId,
    ParserConfidence Confidence,
    string? Callsign,
    double? GroundSpeedKnots,
    double? TrackDegrees,
    string SourceType,
    string CorrelationGroupId,
    bool IsStale,
    IngestionProvenance Provenance,
    string? EmitterCategory = null,
    string? AircraftType = null,
    string? Registration = null,
    string? OperatorName = null,
    bool IsMilitary = false,
    string? RemoteIdSerialNumber = null,
    string? RemoteIdOperatorId = null,
    string? RemoteIdOperationType = null,
    string? RemoteIdUasIdType = null,
    string? RemoteIdUaType = null,
    int? RemoteIdOperatorIdType = null,
    string? RemoteIdOperationTypeSource = null,
    string? RemoteIdMessageType = null,
    double? RemoteIdAltitudeGeodeticMeters = null,
    double? RemoteIdHeightAboveGroundMeters = null,
    double? RemoteIdAltitudeBarometricMeters = null,
    string? RemoteIdAltitudeReference = null,
    double? RemoteIdVerticalSpeedMetersPerSecond = null,
    double? RemoteIdHorizontalAccuracyMeters = null,
    double? RemoteIdVerticalAccuracyMeters = null,
    double? RemoteIdSpeedAccuracyMetersPerSecond = null,
    double? RemoteIdDirectionAccuracyDegrees = null,
    DateTimeOffset? RemoteIdBroadcastAtUtc = null,
    string? RemoteIdRadio = null,
    string? RemoteIdSourceMac = null,
    int? RemoteIdChannel = null,
    double? RemoteIdRssi = null,
    string? RemoteIdReceiverId = null,
    // Mode A code as four octal digits ("7700"), and the ADS-B emergency status as readsb
    // reports it ("none", "general", "nordo"...). Null when the source doesn't report them.
    string? Squawk = null,
    string? Emergency = null,
    // When the squawk/emergency was heard, if later than UpdatedAtUtc (a status report with no
    // newer position). Saved with the track so a restart keeps it.
    DateTimeOffset? StatusHeardAtUtc = null);

public sealed record RemoteIdObservation(
    string Id,
    string? UasId,
    string? UasIdType,
    string? UaType,
    string? OperatorId,
    int? OperatorIdType,
    string? OperationType,
    string? OperationTypeSource,
    string MessageType,
    DateTimeOffset? BroadcastAtUtc,
    DateTimeOffset ReceivedAtUtc,
    double? Latitude,
    double? Longitude,
    double? AltitudeBarometricMeters,
    double? AltitudeGeodeticMeters,
    double? HeightAboveGroundMeters,
    string? AltitudeReference,
    double? GroundSpeedMetersPerSecond,
    double? HeadingDegrees,
    double? VerticalSpeedMetersPerSecond,
    double? HorizontalAccuracyMeters,
    double? VerticalAccuracyMeters,
    double? SpeedAccuracyMetersPerSecond,
    double? DirectionAccuracyDegrees,
    double? OperatorLatitude,
    double? OperatorLongitude,
    int? AreaCount,
    double? AreaRadiusMeters,
    double? AreaCeilingMeters,
    double? AreaFloorMeters,
    string? SelfIdText,
    string? AuthenticationStatus,
    bool? AuthenticationVerifiedBySource,
    string? Radio,
    double? Rssi,
    int? Channel,
    string? ReceiverId,
    string? SourceMac,
    string? ValidationStatus,
    IReadOnlyList<string> ValidationWarnings,
    string? RawPayload,
    string RawReference,
    IngestionProvenance Provenance);

public sealed record RemoteIdFeedConnectRequest(
    string BaseUrl,
    string SnapshotPath = "/api/detections",
    string EventsPath = "/events");

public sealed record RemoteIdFeedSnapshot(
    string Id,
    SourceState State,
    string? BaseUrl,
    string SnapshotPath,
    string EventsPath,
    long AcceptedObservations,
    long RejectedObservations,
    DateTimeOffset? ConnectedAtUtc,
    DateTimeOffset? LastEventAtUtc,
    string? LastError);

public sealed record RemoteIdFeedDiagnostic(
    string Id,
    DateTimeOffset OccurredAtUtc,
    string Severity,
    string Code,
    string Message,
    string? RawReference);

public sealed record SondeFeedConnectRequest(string BaseUrl);

/// <summary>State of the StratoTrace sonde feed.</summary>
public sealed record SondeFeedSnapshot(
    string Id,
    SourceState State,
    string? BaseUrl,
    long AcceptedFrames,
    long RejectedFrames,
    DateTimeOffset? ConnectedAtUtc,
    DateTimeOffset? LastFrameAtUtc,
    string? LastError);

public sealed record SondeFeedDiagnostic(
    string Id,
    DateTimeOffset OccurredAtUtc,
    string Severity,
    string Code,
    string Message,
    string? RawReference);

public sealed record AircraftPositionSample(
    string AircraftIdentifier,
    DateTimeOffset RecordedAtUtc,
    double Latitude,
    double Longitude,
    double? AltitudeFeet,
    double? GroundSpeedKnots,
    double? TrackDegrees);

public sealed record SondeTelemetrySnapshot(
    string Serial,
    DateTimeOffset UpdatedAtUtc,
    double? Latitude,
    double? Longitude,
    double? AltitudeMeters,
    string SourceId,
    ParserConfidence Confidence,
    string? SondeType,
    double? AscentRateMetersPerSecond,
    double? TemperatureCelsius,
    double? HumidityPercent,
    double? PressureHpa,
    string SourceType,
    string CorrelationGroupId,
    bool IsStale,
    IngestionProvenance Provenance,
    int? FrameSequence = null,
    bool CrcValid = true,
    bool BurstKill = false,
    double? BatteryVoltage = null,
    double? FrequencyMHz = null,
    double? Rssi = null);

public sealed record SondePositionSample(
    string Serial,
    DateTimeOffset RecordedAtUtc,
    double Latitude,
    double Longitude,
    double? AltitudeMeters,
    double? AscentRateMetersPerSecond);