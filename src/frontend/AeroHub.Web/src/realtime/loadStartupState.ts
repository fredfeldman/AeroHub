import { getJson, requireJson } from '../api/http.ts'
import { sortAircraftTracks, sortRemoteIdObservations } from '../features/aircraft/tracks.ts'
import { sortAlerts } from '../features/alerts/alerts.ts'
import { sortFeederDiagnostics } from '../features/feeders/sorting.ts'
import { sortHardwareDiagnostics, sortHardwareSources } from '../features/hardware/sorting.ts'
import { sortDiagnostics, sortExternalDiagnostics, sortExternalProcesses } from '../features/imports/sorting.ts'
import { sortMessages } from '../features/messages/sortMessages.ts'
import { sortSondeTracks } from '../features/sondes/sorting.ts'
import type {
  AircraftAlert,
  AircraftTrack,
  DecoderSettings,
  DecoderState,
  Dump1090ConnectionSnapshot,
  ExternalDecoderDiagnostic,
  ExternalDecoderProcess,
  FeederDiagnostic,
  FeederStatus,
  HardwareSource,
  HardwareSourceDiagnostic,
  HealthStatus,
  ImportDiagnostic,
  ImportState,
  Navaid,
  NormalizedAviationMessage,
  OperatorDiagnostics,
  RemoteIdObservation,
  RuntimeSource,
  SondeTrack,
  StorageSnapshot,
  StreamMetrics,
  WefaxDecoderState,
} from '../types.ts'
import type { LiveStores } from './liveStores.ts'

/**
 * Fills every store from the REST API in one round of parallel requests. Throws if the
 * health check fails, so the caller can show the backend as offline; any other request that
 * fails just leaves its slice empty.
 */
export async function loadStartupState(live: LiveStores, signal: AbortSignal): Promise<HealthStatus> {
  const [health, operator, sources, decoders, imports, importDiagnostics, messages, streamMetrics, aircraft, remoteIdObservations, external, externalDiagnostics, wefax, storage, hardwareSources, hardwareDiagnostics, dump1090Status, dump1090Diagnostics, sondes, navaids, feeders, feederDiagnostics, settings, alerts] = await Promise.all([
    requireJson<HealthStatus>('/api/health', signal),
    getJson<OperatorDiagnostics>('/api/diagnostics/operator', signal),
    getJson<RuntimeSource[]>('/api/sources', signal),
    getJson<DecoderState[]>('/api/decoders', signal),
    getJson<ImportState[]>('/api/imports', signal),
    getJson<ImportDiagnostic[]>('/api/imports/diagnostics', signal),
    getJson<NormalizedAviationMessage[]>('/api/messages/recent', signal),
    getJson<StreamMetrics>('/api/streams/synthetic/metrics', signal),
    getJson<AircraftTrack[]>('/api/aircraft', signal),
    getJson<RemoteIdObservation[]>('/api/remote-id/observations?limit=100', signal),
    getJson<ExternalDecoderProcess[]>('/api/external-decoders', signal),
    getJson<ExternalDecoderDiagnostic[]>('/api/external-decoders/diagnostics', signal),
    getJson<WefaxDecoderState>('/api/wefax/state', signal),
    getJson<StorageSnapshot>('/api/storage', signal),
    getJson<HardwareSource[]>('/api/hardware-sources', signal),
    getJson<HardwareSourceDiagnostic[]>('/api/hardware-sources/diagnostics', signal),
    getJson<Dump1090ConnectionSnapshot>('/api/imports/dump1090/status', signal),
    getJson<ImportDiagnostic[]>('/api/imports/dump1090/diagnostics', signal),
    getJson<SondeTrack[]>('/api/sondes', signal),
    getJson<Navaid[]>('/api/navaids?maxDistanceMiles=200', signal),
    getJson<FeederStatus[]>('/api/feeders', signal),
    getJson<FeederDiagnostic[]>('/api/feeders/diagnostics', signal),
    getJson<DecoderSettings>('/api/settings', signal),
    getJson<AircraftAlert[]>('/api/alerts', signal),
  ])

  live.operatorDiagnostics.set(operator)
  live.catalog.set({ sources: sources ?? [], decoders: decoders ?? [], imports: imports ?? [] })
  live.importDiagnostics.set(importDiagnostics ?? [])
  live.messages.set(messages === null ? [] : sortMessages(messages))
  live.streamMetrics.set(streamMetrics)
  live.aircraftTracks.set(aircraft === null ? [] : sortAircraftTracks(aircraft))
  live.remoteIdObservations.set(remoteIdObservations === null ? [] : sortRemoteIdObservations(remoteIdObservations))
  live.externalProcesses.set(external === null ? [] : sortExternalProcesses(external))
  live.externalDiagnostics.set(externalDiagnostics === null ? [] : sortExternalDiagnostics(externalDiagnostics))
  live.wefaxState.set(wefax)
  live.storageSnapshot.set(storage)
  live.hardwareSources.set(hardwareSources === null ? [] : sortHardwareSources(hardwareSources))
  live.hardwareDiagnostics.set(hardwareDiagnostics === null ? [] : sortHardwareDiagnostics(hardwareDiagnostics))
  live.dump1090Status.set(dump1090Status)
  live.dump1090Diagnostics.set(dump1090Diagnostics === null ? [] : sortDiagnostics(dump1090Diagnostics))
  live.sondeTracks.set(sondes === null ? [] : sortSondeTracks(sondes))
  live.navaids.set(navaids ?? [])
  live.feeders.set(feeders ?? [])
  live.feederDiagnostics.set(feederDiagnostics === null ? [] : sortFeederDiagnostics(feederDiagnostics))
  live.decoderSettings.set(settings)
  // Normally the hub connects after this load; on a later reload of startup state the hub
  // already holds a newer alert list (and has announced from it), so don't roll it back.
  if (!live.alertsKnown.get()) {
    live.alerts.set(alerts === null ? [] : sortAlerts(alerts))
    live.alertsKnown.set(alerts !== null)
  }

  return health
}
