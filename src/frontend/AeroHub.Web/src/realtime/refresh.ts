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
  aircraftTracks: (live: LiveStores) => load<AircraftTrack[]>('/api/aircraft', live.aircraftTracks, sortAircraftTracks),
  remoteIdObservations: (live: LiveStores) =>
    load<RemoteIdObservation[]>('/api/remote-id/observations?limit=100', live.remoteIdObservations, sortRemoteIdObservations),
  sondeTracks: (live: LiveStores) => load<SondeTrack[]>('/api/sondes', live.sondeTracks, sortSondeTracks),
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
