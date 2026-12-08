using AeroHub.Contracts;

namespace AeroHub.Core;

public interface IRecordStore
{
    void SaveMessage(NormalizedAviationMessage message);

    IReadOnlyList<NormalizedAviationMessage> GetRecentMessages(int limit);

    /// <summary>Highest persisted message sequence, or 0 when there are no messages.</summary>
    long GetMaxMessageSequence();

    bool SaveTrack(AircraftTrackSnapshot track);

    IReadOnlyList<AircraftTrackSnapshot> GetCurrentTracks(DateTimeOffset utcNow, TimeSpan staleAfter);

    void SaveImportDiagnostic(ImportDiagnostic diagnostic);

    IReadOnlyList<ImportDiagnostic> GetImportDiagnostics(int limit);

    void SavePosition(AircraftPositionSample sample);

    /// <summary>
    /// Saves several tracks and positions together. Stores that can, do it in one transaction;
    /// the default saves them one by one.
    /// </summary>
    void SaveTrackBatch(IReadOnlyList<AircraftTrackSnapshot> tracks, IReadOnlyList<AircraftPositionSample> positions)
    {
        foreach (var track in tracks)
        {
            SaveTrack(track);
        }

        foreach (var position in positions)
        {
            SavePosition(position);
        }
    }

    IReadOnlyList<AircraftPositionSample> GetPositionHistory(string aircraftIdentifier, int limit);

    bool SaveSondeTrack(SondeTelemetrySnapshot track);

    IReadOnlyList<SondeTelemetrySnapshot> GetCurrentSondeTracks(DateTimeOffset utcNow, TimeSpan staleAfter);

    void SaveSondePosition(SondePositionSample sample);

    IReadOnlyList<SondePositionSample> GetSondePositionHistory(string serial, int limit);

    /// <summary>
    /// Saves a new observation. False when it is already saved, or is older than every
    /// observation the store keeps and so isn't kept.
    /// </summary>
    bool SaveRemoteIdObservation(RemoteIdObservation observation);

    /// <summary>
    /// Saves several observations, returning how many new ones were kept. Stores that can,
    /// do it in one write; the default saves them one by one.
    /// </summary>
    int SaveRemoteIdObservationBatch(IReadOnlyList<RemoteIdObservation> observations) =>
        observations.Count(SaveRemoteIdObservation);

    IReadOnlyList<RemoteIdObservation> GetRecentRemoteIdObservations(int limit);

    StorageSnapshot GetSnapshot(DateTimeOffset checkedAtUtc);

    StorageRetentionResult ApplyRetention(StorageRetentionPolicy policy, DateTimeOffset utcNow);

    StorageExportResult ExportSnapshot(string exportName, DateTimeOffset exportedAtUtc);

    /// <summary>
    /// Replaces the saved alerts (active and recently cleared), so an ongoing emergency keeps
    /// its id and raise time across a restart. Stores that don't keep alerts ignore it.
    /// </summary>
    void SaveAlerts(IReadOnlyList<AircraftAlert> alerts)
    {
    }

    /// <summary>The alerts last passed to <see cref="SaveAlerts"/>, or none.</summary>
    IReadOnlyList<AircraftAlert> GetSavedAlerts() => [];
}