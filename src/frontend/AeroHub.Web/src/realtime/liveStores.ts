import { createRfStream, type RfStream } from '../features/rf/rfStream.ts'
import type {
  AircraftAlert,
  AircraftTrack,
  DecoderSettings,
  Dump1090ConnectionSnapshot,
  ExternalDecoderDiagnostic,
  ExternalDecoderProcess,
  FeederDiagnostic,
  FeederStatus,
  HardwareSource,
  HardwareSourceDiagnostic,
  ImportDiagnostic,
  RemoteIdFeedDiagnostic,
  RemoteIdFeedStatus,
  Navaid,
  NormalizedAviationMessage,
  OperatorDiagnostics,
  RemoteIdObservation,
  RuntimeCatalog,
  SondeFeedDiagnostic,
  SondeFeedStatus,
  SondeTrack,
  StorageSnapshot,
  StreamMetrics,
  WefaxDecoderState,
  WefaxImageLine,
} from '../types.ts'
import { createStore, type Store } from './store.ts'

/** Everything the backend pushes over SignalR, held outside React state. */
export type LiveStores = {
  messages: Store<NormalizedAviationMessage[]>
  catalog: Store<RuntimeCatalog>
  importDiagnostics: Store<ImportDiagnostic[]>
  streamMetrics: Store<StreamMetrics | null>
  aircraftTracks: Store<AircraftTrack[]>
  /** Emergency alerts: active ones first, then recently cleared. */
  alerts: Store<AircraftAlert[]>
  /**
   * True once the console holds the backend's alert list (from the startup load or a hub
   * snapshot), so an active alert missing from it is new and needs announcing.
   */
  alertsKnown: Store<boolean>
  remoteIdObservations: Store<RemoteIdObservation[]>
  remoteIdFeedStatus: Store<RemoteIdFeedStatus | null>
  remoteIdFeedDiagnostics: Store<RemoteIdFeedDiagnostic[]>
  sondeTracks: Store<SondeTrack[]>
  sondeFeedStatus: Store<SondeFeedStatus | null>
  sondeFeedDiagnostics: Store<SondeFeedDiagnostic[]>
  externalProcesses: Store<ExternalDecoderProcess[]>
  externalDiagnostics: Store<ExternalDecoderDiagnostic[]>
  wefaxState: Store<WefaxDecoderState | null>
  wefaxLines: Store<WefaxImageLine[]>
  hardwareSources: Store<HardwareSource[]>
  hardwareDiagnostics: Store<HardwareSourceDiagnostic[]>
  dump1090Status: Store<Dump1090ConnectionSnapshot | null>
  dump1090Diagnostics: Store<ImportDiagnostic[]>
  feeders: Store<FeederStatus[]>
  feederDiagnostics: Store<FeederDiagnostic[]>
  decoderSettings: Store<DecoderSettings | null>
  rf: RfStream
  /** Operator-set WEFAX invert/slant, reseeded whenever the hub reports decoder state. */
  wefaxControls: Store<WefaxControls>
  /** WEFAX control requests still in flight; while any are, hub echoes don't reseed the controls. */
  wefaxControlsPending: Store<number>
  /** Fetched over HTTP rather than pushed, but shared by several panels. */
  operatorDiagnostics: Store<OperatorDiagnostics | null>
  storageSnapshot: Store<StorageSnapshot | null>
  navaids: Store<Navaid[]>
  /** Status line per import button, shared by the Imports panel and the feature panels. */
  importStatus: Store<Record<string, string>>
  activity: Store<string[]>
  isInitialLoad: Store<boolean>
}

export type WefaxControls = { isInverted: boolean; slantCorrection: number }

export function createLiveStores(): LiveStores {
  return {
    messages: createStore<NormalizedAviationMessage[]>([]),
    catalog: createStore<RuntimeCatalog>({ sources: [], decoders: [], imports: [] }),
    importDiagnostics: createStore<ImportDiagnostic[]>([]),
    streamMetrics: createStore<StreamMetrics | null>(null),
    aircraftTracks: createStore<AircraftTrack[]>([]),
    alerts: createStore<AircraftAlert[]>([]),
    alertsKnown: createStore(false),
    remoteIdObservations: createStore<RemoteIdObservation[]>([]),
    remoteIdFeedStatus: createStore<RemoteIdFeedStatus | null>(null),
    remoteIdFeedDiagnostics: createStore<RemoteIdFeedDiagnostic[]>([]),
    sondeTracks: createStore<SondeTrack[]>([]),
    sondeFeedStatus: createStore<SondeFeedStatus | null>(null),
    sondeFeedDiagnostics: createStore<SondeFeedDiagnostic[]>([]),
    externalProcesses: createStore<ExternalDecoderProcess[]>([]),
    externalDiagnostics: createStore<ExternalDecoderDiagnostic[]>([]),
    wefaxState: createStore<WefaxDecoderState | null>(null),
    wefaxLines: createStore<WefaxImageLine[]>([]),
    hardwareSources: createStore<HardwareSource[]>([]),
    hardwareDiagnostics: createStore<HardwareSourceDiagnostic[]>([]),
    dump1090Status: createStore<Dump1090ConnectionSnapshot | null>(null),
    dump1090Diagnostics: createStore<ImportDiagnostic[]>([]),
    feeders: createStore<FeederStatus[]>([]),
    feederDiagnostics: createStore<FeederDiagnostic[]>([]),
    decoderSettings: createStore<DecoderSettings | null>(null),
    rf: createRfStream(),
    wefaxControls: createStore<WefaxControls>({ isInverted: false, slantCorrection: 0 }),
    wefaxControlsPending: createStore(0),
    operatorDiagnostics: createStore<OperatorDiagnostics | null>(null),
    storageSnapshot: createStore<StorageSnapshot | null>(null),
    navaids: createStore<Navaid[]>([]),
    importStatus: createStore<Record<string, string>>({}),
    activity: createStore<string[]>([]),
    isInitialLoad: createStore(true),
  }
}

const ACTIVITY_HISTORY = 8

/** Adds a timestamped line to the sidebar's recent-activity list. */
export function logActivity(stores: Pick<LiveStores, 'activity'>, message: string) {
  const timestamp = new Date().toLocaleTimeString()
  stores.activity.set((current) => [`${timestamp} — ${message}`, ...current].slice(0, ACTIVITY_HISTORY))
}
