import { createRfStream, type RfStream } from '../features/rf/rfStream.ts'
import type {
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
  NormalizedAviationMessage,
  RemoteIdObservation,
  RuntimeCatalog,
  SondeTrack,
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
  remoteIdObservations: Store<RemoteIdObservation[]>
  sondeTracks: Store<SondeTrack[]>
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
}

export function createLiveStores(): LiveStores {
  return {
    messages: createStore<NormalizedAviationMessage[]>([]),
    catalog: createStore<RuntimeCatalog>({ sources: [], decoders: [], imports: [] }),
    importDiagnostics: createStore<ImportDiagnostic[]>([]),
    streamMetrics: createStore<StreamMetrics | null>(null),
    aircraftTracks: createStore<AircraftTrack[]>([]),
    remoteIdObservations: createStore<RemoteIdObservation[]>([]),
    sondeTracks: createStore<SondeTrack[]>([]),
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
  }
}
