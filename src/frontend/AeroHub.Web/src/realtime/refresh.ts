import { getJson } from '../api/http.ts'
import { sortAircraftTracks, sortRemoteIdObservations } from '../features/aircraft/tracks.ts'
import { sortFeederDiagnostics } from '../features/feeders/sorting.ts'
import { sortHardwareDiagnostics, sortHardwareSources } from '../features/hardware/sorting.ts'
import { sortDiagnostics, sortExternalDiagnostics, sortExternalProcesses } from '../features/imports/sorting.ts'
import { sortMessages } from '../features/messages/sortMessages.ts'
import { sortSondeTracks } from '../features/sondes/sorting.ts'
import type {
  AircraftTrack,
  DecoderSettings,
  ExternalDecoderDiagnostic,
  ExternalDecoderProcess,
  FeederDiagnostic,
  FeederStatus,
  HardwareSource,
  HardwareSourceDiagnostic,
  ImportDiagnostic,
  ImportState,
  NormalizedAviationMessage,
  OperatorDiagnostics,
  RemoteIdObservation,
  SondeTrack,
  StorageSnapshot,
  StreamMetrics,
  WefaxDecoderState,
} from '../types.ts'
import { RECENT_REMOTE_ID_OBSERVATIONS } from './hubClient.ts'
import type { LiveStores } from './liveStores.ts'
import type { Store } from './store.ts'

/** Fetches a resource and stores it; a failed request leaves the store as it was. */
async function load<T>(path: string, store: Store<T>, transform: (data: T) => T = (data) => data) {
  const data = await getJson<T>(path)

  if (data !== null) {
    store.set(transform(data))
  }
}

/**
 * Re-reads a list the hub also updates item by item. Items the hub changed or added while the
 * request was in flight are newer than the response, so they are kept; everything else comes
 * from the response (including removals). Replacing the whole list dropped those updates
 * until the next one for the same item.
 */
async function loadMerged<T>(path: string, store: Store<T[]>, key: (item: T) => string, sort: (items: T[]) => T[]) {
  const before = new Map(store.get().map((item) => [key(item), item]))
  const data = await getJson<T[]>(path)

  if (data === null) {
    return
  }

  const byKey = new Map(data.map((item) => [key(item), item]))

  for (const item of store.get()) {
    // Changed (or new) since the request started: the hub's copy wins.
    if (before.get(key(item)) !== item) {
      byKey.set(key(item), item)
    }
  }

  store.set(sort([...byKey.values()]))
}

/**
 * Re-reads one slice from the API after an action, for the cases where the action's own
 * response does not carry it and waiting for the hub would leave the panel stale.
 */
export const refresh = {
  messages: (live: LiveStores) => load<NormalizedAviationMessage[]>('/api/messages/recent', live.messages, sortMessages),
  imports: async (live: LiveStores) => {
    const imports = await getJson<ImportState[]>('/api/imports')

    if (imports !== null) {
      live.catalog.set((current) => ({ ...current, imports }))
    }
  },
  importDiagnostics: (live: LiveStores) => load<ImportDiagnostic[]>('/api/imports/diagnostics', live.importDiagnostics, sortDiagnostics),
  streamMetrics: (live: LiveStores) => load<StreamMetrics | null>('/api/streams/synthetic/metrics', live.streamMetrics),
  aircraftTracks: (live: LiveStores) =>
    loadMerged<AircraftTrack>('/api/aircraft', live.aircraftTracks, (track) => track.aircraftIdentifier, sortAircraftTracks),
  remoteIdObservations: (live: LiveStores) =>
    loadMerged<RemoteIdObservation>('/api/remote-id/observations?limit=100', live.remoteIdObservations, (observation) => observation.id, (observations) =>
      sortRemoteIdObservations(observations).slice(0, RECENT_REMOTE_ID_OBSERVATIONS)),
  sondeTracks: (live: LiveStores) => loadMerged<SondeTrack>('/api/sondes', live.sondeTracks, (sonde) => sonde.serial, sortSondeTracks),
  externalProcesses: (live: LiveStores) => load<ExternalDecoderProcess[]>('/api/external-decoders', live.externalProcesses, sortExternalProcesses),
  externalDiagnostics: (live: LiveStores) =>
    load<ExternalDecoderDiagnostic[]>('/api/external-decoders/diagnostics', live.externalDiagnostics, sortExternalDiagnostics),
  wefaxState: (live: LiveStores) => load<WefaxDecoderState | null>('/api/wefax/state', live.wefaxState),
  /** Storage counts feed the operator summary too, so both are re-read together. */
  storage: async (live: LiveStores) => {
    await load<StorageSnapshot | null>('/api/storage', live.storageSnapshot)
    await load<OperatorDiagnostics | null>('/api/diagnostics/operator', live.operatorDiagnostics)
  },
  hardwareSources: (live: LiveStores) => load<HardwareSource[]>('/api/hardware-sources', live.hardwareSources, sortHardwareSources),
  hardwareDiagnostics: (live: LiveStores) =>
    load<HardwareSourceDiagnostic[]>('/api/hardware-sources/diagnostics', live.hardwareDiagnostics, sortHardwareDiagnostics),
  dump1090Diagnostics: (live: LiveStores) => load<ImportDiagnostic[]>('/api/imports/dump1090/diagnostics', live.dump1090Diagnostics, sortDiagnostics),
  feeders: (live: LiveStores) => load<FeederStatus[]>('/api/feeders', live.feeders),
  feederDiagnostics: (live: LiveStores) => load<FeederDiagnostic[]>('/api/feeders/diagnostics', live.feederDiagnostics, sortFeederDiagnostics),
  settings: (live: LiveStores) => load<DecoderSettings | null>('/api/settings', live.decoderSettings),
}

/** Runs refreshes one after another, in order, as the old handlers did. */
export async function refreshInOrder(live: LiveStores, steps: Array<(live: LiveStores) => Promise<void>>) {
  for (const step of steps) {
    await step(live)
  }
}
