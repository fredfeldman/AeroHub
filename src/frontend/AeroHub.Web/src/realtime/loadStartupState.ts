import { getJson, requireJson } from '../api/http.ts'
import { sortAircraftTracks, sortRemoteIdObservations } from '../features/aircraft/tracks.ts'
import { sortAlerts } from '../features/alerts/alerts.ts'
import { sortFeederDiagnostics } from '../features/feeders/sorting.ts'
import { sortHardwareDiagnostics, sortHardwareSources } from '../features/hardware/sorting.ts'
import { sortDiagnostics, sortExternalDiagnostics, sortExternalProcesses } from '../features/imports/sorting.ts'
import { sortMessages } from '../features/messages/sortMessages.ts'
import { sortSondeTracks } from '../features/sondes/sorting.ts'
import { sortRemoteIdFeedDiagnostics } from '../features/drones/sorting.ts'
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
  RemoteIdFeedDiagnostic,
  RemoteIdFeedStatus,
  RemoteIdObservation,
  RuntimeSource,
  SondeFeedDiagnostic,
  SondeFeedStatus,
  SondeTrack,
  StorageSnapshot,
  StreamMetrics,
  WefaxDecoderState,
} from '../types.ts'
import type { LiveStores } from './liveStores.ts'
import type { Store } from './store.ts'

/**
 * Fills every store from the REST API in one round of parallel requests. Throws if the
 * health check fails, so the caller can show the backend as offline; any other request that
 * fails just leaves its slice empty.
 *
 * A store that changed while the requests were in flight is left alone: the hub (connected
 * after a slow load's fallback, or already connected on a reload) has newer data for it than
 * these responses.
 */
export async function loadStartupState(live: LiveStores, signal: AbortSignal): Promise<HealthStatus> {
  const before = new Map<Store<unknown>, unknown>()
  const liveStores = [
    live.operatorDiagnostics, live.catalog, live.importDiagnostics, live.messages, live.streamMetrics,
    live.aircraftTracks, live.remoteIdObservations, live.remoteIdFeedStatus, live.remoteIdFeedDiagnostics, live.externalProcesses, live.externalDiagnostics,
    live.wefaxState, live.storageSnapshot, live.hardwareSources, live.hardwareDiagnostics,
    live.dump1090Status, live.dump1090Diagnostics, live.sondeTracks, live.sondeFeedStatus, live.sondeFeedDiagnostics, live.navaids, live.feeders,
    live.feederDiagnostics, live.decoderSettings,
  ] as Store<unknown>[]

  for (const store of liveStores) {
    before.set(store, store.get())
  }

  // A failed request (null) leaves the slice as it is: empty on the first load, and the data
  // already shown when this runs again after the backend comes back.
  function apply<T, R>(store: Store<T>, response: R | null, toValue: (response: R) => T) {
    if (response !== null && store.get() === before.get(store as Store<unknown>)) {
      store.set(toValue(response))
    }
  }

  const same = <T,>(value: T) => value

  const [health, operator, sources, decoders, imports, importDiagnostics, messages, streamMetrics, aircraft, remoteIdObservations, remoteIdFeed, remoteIdFeedDiagnostics, external, externalDiagnostics, wefax, storage, hardwareSources, hardwareDiagnostics, dump1090Status, dump1090Diagnostics, sondes, navaids, feeders, feederDiagnostics, settings, alerts, sondeFeed, sondeFeedDiagnostics] = await Promise.all([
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
    getJson<RemoteIdFeedStatus>('/api/remote-id/feed', signal),
    getJson<RemoteIdFeedDiagnostic[]>('/api/remote-id/feed/diagnostics', signal),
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
    getJson<SondeFeedStatus>('/api/sondes/feed', signal),
    getJson<SondeFeedDiagnostic[]>('/api/sondes/feed/diagnostics', signal),
  ])

  apply(live.operatorDiagnostics, operator, same)
  if (sources !== null || decoders !== null || imports !== null) {
    const current = live.catalog.get()
    apply(live.catalog, true, () => ({ sources: sources ?? current.sources, decoders: decoders ?? current.decoders, imports: imports ?? current.imports }))
  }
  apply(live.importDiagnostics, importDiagnostics, same)
  apply(live.messages, messages, sortMessages)
  apply(live.streamMetrics, streamMetrics, same)
  apply(live.aircraftTracks, aircraft, sortAircraftTracks)
  apply(live.remoteIdObservations, remoteIdObservations, sortRemoteIdObservations)
  apply(live.remoteIdFeedStatus, remoteIdFeed, same)
  apply(live.remoteIdFeedDiagnostics, remoteIdFeedDiagnostics, sortRemoteIdFeedDiagnostics)
  apply(live.externalProcesses, external, sortExternalProcesses)
  apply(live.externalDiagnostics, externalDiagnostics, sortExternalDiagnostics)
  apply(live.wefaxState, wefax, same)
  apply(live.storageSnapshot, storage, same)
  apply(live.hardwareSources, hardwareSources, sortHardwareSources)
  apply(live.hardwareDiagnostics, hardwareDiagnostics, sortHardwareDiagnostics)
  apply(live.dump1090Status, dump1090Status, same)
  apply(live.dump1090Diagnostics, dump1090Diagnostics, sortDiagnostics)
  apply(live.sondeTracks, sondes, sortSondeTracks)
  apply(live.sondeFeedStatus, sondeFeed, same)
  apply(live.sondeFeedDiagnostics, sondeFeedDiagnostics, sortRemoteIdFeedDiagnostics)
  apply(live.navaids, navaids, same)
  apply(live.feeders, feeders, same)
  apply(live.feederDiagnostics, feederDiagnostics, sortFeederDiagnostics)
  apply(live.decoderSettings, settings, same)
  // Normally the hub connects after this load; on a later reload of startup state the hub
  // already holds a newer alert list (and has announced from it), so don't roll it back.
  if (!live.alertsKnown.get()) {
    live.alerts.set(alerts === null ? [] : sortAlerts(alerts))
    live.alertsKnown.set(alerts !== null)
  }

  return health
}
