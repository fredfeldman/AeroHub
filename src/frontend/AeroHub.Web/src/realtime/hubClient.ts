import { HubConnectionBuilder, HubConnectionState } from '@microsoft/signalr'
import { mergeAircraftTracks, sortAircraftTracks, sortRemoteIdObservations } from '../features/aircraft/tracks.ts'
import { sortFeederDiagnostics } from '../features/feeders/sorting.ts'
import { sortHardwareDiagnostics, sortHardwareSources } from '../features/hardware/sorting.ts'
import { sortDiagnostics, sortExternalDiagnostics, sortExternalProcesses } from '../features/imports/sorting.ts'
import { sortMessages } from '../features/messages/sortMessages.ts'
import { sortSondeTracks } from '../features/sondes/sorting.ts'
import { sortRemoteIdFeedDiagnostics } from '../features/drones/sorting.ts'
import { applyAlert, describeAlertAircraft, newlyActiveAlerts, sortAlerts } from '../features/alerts/alerts.ts'
import { notifyAlertRaised } from '../features/alerts/notifications.ts'
import { soundAlertRaised } from '../features/alerts/sound.ts'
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
  ImportState,
  NormalizedAviationMessage,
  RemoteIdFeedDiagnostic,
  RemoteIdFeedStatus,
  RemoteIdObservation,
  SondeFeedDiagnostic,
  SondeFeedStatus,
  SondeTrack,
  SpectrumFrame,
  StreamMetrics,
  WaterfallRows,
  WefaxDecoderState,
  WefaxLineBatch,
} from '../types.ts'
import { logActivity, type LiveStores } from './liveStores.ts'
import { upsertBy } from './store.ts'

const RECENT_MESSAGES = 25
const RECENT_DIAGNOSTICS = 25
export const RECENT_REMOTE_ID_OBSERVATIONS = 100
const WEFAX_LINE_HISTORY = 140

export type HubCallbacks = {
  onStateChange(state: HubConnectionState): void
}

const byId = (item: { id: string }) => item.id

/** Routes every hub event into the live stores. Exported for tests. */
export function registerHubHandlers(on: (event: string, handler: (payload: never) => void) => void, stores: LiveStores) {
  const handle = <T,>(event: string, handler: (payload: T) => void) => on(event, handler as (payload: never) => void)

  handle<NormalizedAviationMessage[]>('message.snapshot', (snapshot) => stores.messages.set(sortMessages(snapshot)))
  handle<NormalizedAviationMessage>('message.received', (message) =>
    stores.messages.set((current) => upsertBy(current, message, byId, sortMessages, RECENT_MESSAGES)))

  handle<ImportDiagnostic[]>('import.diagnostic.snapshot', (snapshot) => stores.importDiagnostics.set(sortDiagnostics(snapshot)))
  handle<ImportDiagnostic>('import.diagnostic', (diagnostic) =>
    stores.importDiagnostics.set((current) => upsertBy(current, diagnostic, byId, sortDiagnostics, RECENT_DIAGNOSTICS)))
  handle<ImportState>('import.updated', (updated) =>
    stores.catalog.set((current) => ({
      ...current,
      imports: [...current.imports.filter((item) => item.id !== updated.id), updated].sort((left, right) => left.id.localeCompare(right.id)),
    })))

  handle<SpectrumFrame>('spectrum.frame', (frame) => stores.rf.pushFrame(frame))
  handle<WaterfallRows>('waterfall.rows', (rows) => stores.rf.pushRows(rows.rows))
  handle<StreamMetrics>('stream.metrics', (metrics) => stores.streamMetrics.set(metrics))

  handle<AircraftTrack[]>('aircraft.snapshot', (snapshot) => stores.aircraftTracks.set(sortAircraftTracks(snapshot)))
  // The backend coalesces track updates and sends the latest per aircraft a few times a
  // second, so a busy sky costs one store update per batch rather than one per aircraft.
  handle<AircraftTrack[]>('aircraft.batch', (batch) => stores.aircraftTracks.set((current) => mergeAircraftTracks(current, batch)))

  handle<RemoteIdObservation[]>('remote-id.observation.snapshot', (snapshot) => stores.remoteIdObservations.set(sortRemoteIdObservations(snapshot)))
  handle<RemoteIdObservation>('remote-id.observation', (observation) =>
    stores.remoteIdObservations.set((current) => upsertBy(current, observation, byId, sortRemoteIdObservations, RECENT_REMOTE_ID_OBSERVATIONS)))

  handle<RemoteIdFeedStatus>('remote-id.feed.snapshot', (snapshot) => stores.remoteIdFeedStatus.set(snapshot))
  handle<RemoteIdFeedStatus>('remote-id.feed.updated', (snapshot) => stores.remoteIdFeedStatus.set(snapshot))
  handle<RemoteIdFeedDiagnostic[]>('remote-id.feed.diagnostic.snapshot', (snapshot) => stores.remoteIdFeedDiagnostics.set(sortRemoteIdFeedDiagnostics(snapshot)))
  handle<RemoteIdFeedDiagnostic>('remote-id.feed.diagnostic', (diagnostic) =>
    stores.remoteIdFeedDiagnostics.set((current) => upsertBy(current, diagnostic, byId, sortRemoteIdFeedDiagnostics, RECENT_DIAGNOSTICS)))
  handle<SondeFeedStatus>('sonde.feed.snapshot', (snapshot) => stores.sondeFeedStatus.set(snapshot))
  handle<SondeFeedStatus>('sonde.feed.updated', (snapshot) => stores.sondeFeedStatus.set(snapshot))
  handle<SondeFeedDiagnostic[]>('sonde.feed.diagnostic.snapshot', (snapshot) => stores.sondeFeedDiagnostics.set(sortRemoteIdFeedDiagnostics(snapshot)))
  handle<SondeFeedDiagnostic>('sonde.feed.diagnostic', (diagnostic) =>
    stores.sondeFeedDiagnostics.set((current) => upsertBy(current, diagnostic, byId, sortRemoteIdFeedDiagnostics, RECENT_DIAGNOSTICS)))

  handle<SondeTrack[]>('sonde.snapshot', (snapshot) => stores.sondeTracks.set(sortSondeTracks(snapshot)))
  handle<SondeTrack>('sonde.updated', (track) => stores.sondeTracks.set((current) => upsertBy(current, track, (item) => item.serial, sortSondeTracks)))

  handle<ExternalDecoderProcess[]>('external.snapshot', (snapshot) => stores.externalProcesses.set(sortExternalProcesses(snapshot)))
  handle<ExternalDecoderProcess>('external.updated', (updated) =>
    stores.externalProcesses.set((current) => upsertBy(current, updated, byId, sortExternalProcesses)))
  handle<ExternalDecoderDiagnostic[]>('external.diagnostic.snapshot', (snapshot) => stores.externalDiagnostics.set(sortExternalDiagnostics(snapshot)))
  handle<ExternalDecoderDiagnostic>('external.diagnostic', (diagnostic) =>
    stores.externalDiagnostics.set((current) => upsertBy(current, diagnostic, byId, sortExternalDiagnostics, RECENT_DIAGNOSTICS)))

  handle<WefaxDecoderState>('wefax.state', (state) => {
    stores.wefaxState.set(state)
    // A pushed decoder state also reseeds the operator's invert/slant controls, but not while
    // the operator is changing them: each slider step's echo would arrive after newer local
    // steps and make the slider jump back during a drag.
    if (stores.wefaxControlsPending.get() === 0) {
      stores.wefaxControls.set({ isInverted: state.isInverted, slantCorrection: state.slantCorrection })
    }
  })
  handle<WefaxLineBatch>('wefax.lines', (batch) => {
    stores.wefaxState.set(batch.state)
    stores.wefaxLines.set((current) => [...current, ...batch.lines].slice(-WEFAX_LINE_HISTORY))
  })

  handle<HardwareSource[]>('hardware.snapshot', (snapshot) => stores.hardwareSources.set(sortHardwareSources(snapshot)))
  handle<HardwareSource>('hardware.updated', (updated) => stores.hardwareSources.set((current) => upsertBy(current, updated, byId, sortHardwareSources)))
  handle<HardwareSourceDiagnostic[]>('hardware.diagnostic.snapshot', (snapshot) => stores.hardwareDiagnostics.set(sortHardwareDiagnostics(snapshot)))
  handle<HardwareSourceDiagnostic>('hardware.diagnostic', (diagnostic) =>
    stores.hardwareDiagnostics.set((current) => upsertBy(current, diagnostic, byId, sortHardwareDiagnostics, RECENT_DIAGNOSTICS)))

  handle<Dump1090ConnectionSnapshot>('dump1090.snapshot', (snapshot) => stores.dump1090Status.set(snapshot))
  handle<Dump1090ConnectionSnapshot>('dump1090.updated', (snapshot) => stores.dump1090Status.set(snapshot))
  handle<ImportDiagnostic[]>('dump1090.diagnostic.snapshot', (snapshot) => stores.dump1090Diagnostics.set(sortDiagnostics(snapshot)))
  handle<ImportDiagnostic>('dump1090.diagnostic', (diagnostic) =>
    stores.dump1090Diagnostics.set((current) => upsertBy(current, diagnostic, byId, sortDiagnostics, RECENT_DIAGNOSTICS)))

  handle<FeederStatus[]>('feeder.snapshot', (snapshot) => stores.feeders.set(snapshot))
  handle<FeederStatus>('feeder.updated', (updated) =>
    stores.feeders.set((current) => [...current.filter((item) => item.id !== updated.id), updated].sort((a, b) => a.id.localeCompare(b.id))))
  handle<FeederDiagnostic[]>('feeder.diagnostic.snapshot', (snapshot) => stores.feederDiagnostics.set(sortFeederDiagnostics(snapshot)))
  handle<FeederDiagnostic>('feeder.diagnostic', (diagnostic) =>
    stores.feederDiagnostics.set((current) => upsertBy(current, diagnostic, byId, sortFeederDiagnostics, RECENT_DIAGNOSTICS)))

  const announceAlert = (alert: AircraftAlert) => {
    logActivity(stores, `ALERT ${describeAlertAircraft(alert)}: ${alert.description}`)
    notifyAlertRaised(alert)
    soundAlertRaised(alert)
  }

  // Once the console holds the alert list (from the startup load or an earlier snapshot), an
  // active alert it hasn't seen was raised while it was loading or disconnected, so it still
  // needs announcing. Without a list (the startup load failed) everything would look new.
  handle<AircraftAlert[]>('alert.snapshot', (snapshot) => {
    const missed = stores.alertsKnown.get() ? newlyActiveAlerts(stores.alerts.get(), snapshot) : []
    stores.alertsKnown.set(true)
    stores.alerts.set(sortAlerts(snapshot))
    missed.forEach(announceAlert)
  })
  handle<AircraftAlert>('alert.raised', (alert) => {
    stores.alerts.set((current) => applyAlert(current, alert))
    announceAlert(alert)
  })
  handle<AircraftAlert>('alert.cleared', (alert) => stores.alerts.set((current) => applyAlert(current, alert)))

  handle<DecoderSettings>('settings.snapshot', (snapshot) => stores.decoderSettings.set(snapshot))
  handle<DecoderSettings>('settings.updated', (updated) => stores.decoderSettings.set(updated))
}

/**
 * Wait before the nth restart (0-based) once SignalR's own reconnect has given up or the first
 * connect failed: 2 s, 4 s, 8 s, 16 s, then every 30 s until the backend is back.
 */
export function restartDelayMs(attempt: number): number {
  return Math.min(30_000, 2_000 * 2 ** attempt)
}

/** Hub methods that send a snapshot, in the order a (re)connected console asks for them. Exported for tests. */
export const SNAPSHOT_REQUESTS: ReadonlyArray<readonly [method: string, ...args: number[]]> = [
  ['GetAlerts'],
  ['GetAircraftTracks'],
  ['GetRecentMessages', 50],
  ['GetRecentImportDiagnostics', 50],
  ['GetStreamMetrics'],
  ['GetRemoteIdObservations', 100],
  ['GetRemoteIdFeedStatus'],
  ['GetRemoteIdFeedDiagnostics', 50],
  ['GetSondeTracks'],
  ['GetSondeFeedStatus'],
  ['GetSondeFeedDiagnostics', 50],
  ['GetExternalDecoderProcesses'],
  ['GetExternalDecoderDiagnostics', 50],
  ['GetWefaxState'],
  ['GetHardwareSources'],
  ['GetHardwareSourceDiagnostics', 50],
  ['GetDump1090Status'],
  ['GetDump1090Diagnostics', 50],
  ['GetFeeders'],
  ['GetFeederDiagnostics', 50],
  ['GetSettings'],
]

/**
 * Asks for every snapshot, alerts and aircraft first, each request on its own: one failing hub
 * method must not stop the console catching up on the emergencies it missed. Exported for tests.
 */
export async function requestAllSnapshots(invoke: (method: string, ...args: number[]) => Promise<unknown>, isConnected: () => boolean) {
  for (const [method, ...args] of SNAPSHOT_REQUESTS) {
    if (!isConnected()) {
      return
    }

    try {
      await invoke(method, ...args)
    } catch {
      // That panel keeps its last data until the next reconnect; the rest still refresh.
    }
  }
}

/** Connects to the hub, feeds the stores, and requests snapshots on (re)connect. Returns a disposer. */
export function connectHub(stores: LiveStores, callbacks: HubCallbacks): () => void {
  let disposed = false
  const connection = new HubConnectionBuilder()
    .withUrl('/hubs/aerohub')
    .withAutomaticReconnect()
    .build()

  registerHubHandlers((event, handler) => connection.on(event, handler), stores)

  connection.onreconnecting(() => {
    if (!disposed) {
      callbacks.onStateChange(HubConnectionState.Reconnecting)
      logActivity(stores, 'Live updates disconnected, reconnecting…')
    }
  })
  connection.onreconnected(() => {
    if (!disposed) {
      callbacks.onStateChange(HubConnectionState.Connected)
      logActivity(stores, 'Live updates reconnected')
    }
    void requestSnapshots()
  })
  connection.onclose(() => {
    if (!disposed) {
      callbacks.onStateChange(HubConnectionState.Disconnected)
      logActivity(stores, 'Live updates lost; retrying until the backend is back')
      scheduleRestart()
    }
  })

  // SignalR's automatic reconnect gives up after about 42 s. Without this, a longer backend
  // outage (or one at page load) would leave the console without alerts until a reload.
  let restartHandle: ReturnType<typeof setTimeout> | undefined
  let restartAttempt = 0

  function scheduleRestart() {
    if (disposed || restartHandle !== undefined) {
      return
    }

    restartHandle = setTimeout(() => {
      restartHandle = undefined
      if (!disposed && connection.state === HubConnectionState.Disconnected) {
        void start()
      }
    }, restartDelayMs(restartAttempt++))
  }

  const requestSnapshots = () =>
    requestAllSnapshots(
      (method, ...args) => connection.invoke(method, ...args),
      () => connection.state === HubConnectionState.Connected,
    )

  async function start() {
    try {
      await connection.start()

      if (disposed) {
        await connection.stop()
        return
      }

      restartAttempt = 0
      callbacks.onStateChange(connection.state)
      await requestSnapshots()
    } catch {
      if (!disposed && connection.state === HubConnectionState.Disconnected) {
        callbacks.onStateChange(HubConnectionState.Disconnected)
        scheduleRestart()
      }
    }
  }

  // Deferred so React StrictMode's mount/unmount/mount doesn't start two connections.
  const startHandle = setTimeout(() => {
    void start()
  }, 0)

  return () => {
    disposed = true
    clearTimeout(startHandle)
    clearTimeout(restartHandle)
    void connection.stop()
  }
}
