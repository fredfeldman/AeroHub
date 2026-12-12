import { describe, expect, it } from 'vitest'
import type { AircraftAlert, AircraftTrack, NormalizedAviationMessage, WefaxDecoderState, WefaxImageLine } from '../types.ts'
import { registerHubHandlers, requestAllSnapshots, restartDelayMs } from './hubClient.ts'
import { createLiveStores } from './liveStores.ts'

function setup() {
  const handlers = new Map<string, (payload: never) => void>()
  const stores = createLiveStores()
  registerHubHandlers((event, handler) => handlers.set(event, handler), stores)
  const emit = (event: string, payload: unknown) => {
    const handler = handlers.get(event)
    if (!handler) throw new Error(`No handler for ${event}`)
    handler(payload as never)
  }
  return { stores, emit }
}

function track(id: string, altitudeFeet?: number) {
  return { aircraftIdentifier: id, altitudeFeet } as AircraftTrack
}

function alert(id: string, aircraftIdentifier: string): AircraftAlert {
  return {
    id,
    aircraftIdentifier,
    kind: 'emergency',
    severity: 'Critical',
    description: 'Squawk 7700: general emergency',
    raisedAtUtc: '2026-12-04T12:00:00Z',
    lastSeenAtUtc: '2026-12-04T12:00:00Z',
    isActive: true,
  }
}

describe('registerHubHandlers', () => {
  it('announces alerts raised while loading or disconnected, but not those the console already had', () => {
    const { stores, emit } = setup()
    // The startup load returned alert-1.
    stores.alerts.set([alert('alert-1', 'A1B2C3')])
    stores.alertsKnown.set(true)

    // First connect: alert-2 was raised between the startup load and the hub connecting.
    emit('alert.snapshot', [alert('alert-1', 'A1B2C3'), alert('alert-2', 'D4E5F6')])
    expect(stores.activity.get()).toHaveLength(1)
    expect(stores.activity.get()[0]).toContain('ALERT D4E5F6')

    // Reconnect: alert-3 was raised during the outage.
    emit('alert.snapshot', [alert('alert-1', 'A1B2C3'), alert('alert-2', 'D4E5F6'), alert('alert-3', 'C0FFEE')])

    const activity = stores.activity.get()
    expect(activity).toHaveLength(2)
    expect(activity[0]).toContain('ALERT C0FFEE')
    expect(stores.alerts.get().map((item) => item.id)).toContain('alert-3')
  })

  it('does not announce the first snapshot when the startup load had no alert list', () => {
    const { stores, emit } = setup()

    emit('alert.snapshot', [alert('alert-1', 'A1B2C3')])

    expect(stores.activity.get()).toHaveLength(0)
    expect(stores.alertsKnown.get()).toBe(true)
  })

  it('announces an emergency that ended and began again during an outage', () => {
    const { stores, emit } = setup()
    emit('alert.snapshot', [alert('alert-100-1', 'A1B2C3')])

    emit('alert.snapshot', [alert('alert-100-2', 'A1B2C3')])

    expect(stores.activity.get()).toHaveLength(1)
    expect(stores.alerts.get().map((item) => item.id)).toEqual(['alert-100-2'])
  })

  it('merges aircraft batches into the snapshot', () => {
    const { stores, emit } = setup()
    emit('aircraft.snapshot', [track('A00000', 1000)])
    emit('aircraft.batch', [track('A00000', 2000), track('B00000')])

    const tracks = stores.aircraftTracks.get()
    expect(tracks).toHaveLength(2)
    expect(tracks.find((item) => item.aircraftIdentifier === 'A00000')?.altitudeFeet).toBe(2000)
  })

  it('keeps only the 25 most recent messages', () => {
    const { stores, emit } = setup()
    for (let index = 0; index < 30; index++) {
      emit('message.received', { id: `m${index}`, sequence: index, warnings: [] } as unknown as NormalizedAviationMessage)
    }
    expect(stores.messages.get()).toHaveLength(25)
    expect(stores.messages.get()[0].id).toBe('m29')
  })

  it('stores WEFAX state and reseeds the invert/slant controls from it', () => {
    const { stores, emit } = setup()
    const state = { syncState: 'Locked', isInverted: true, slantCorrection: 1.5 } as unknown as WefaxDecoderState
    emit('wefax.state', state)

    expect(stores.wefaxState.get()).toBe(state)
    expect(stores.wefaxControls.get()).toEqual({ isInverted: true, slantCorrection: 1.5 })
  })

  it('does not reseed the controls from hub echoes while a control change is in flight', () => {
    const { stores, emit } = setup()
    // The operator has dragged the slider to 3; the echo of an earlier step (1) arrives late.
    stores.wefaxControls.set({ isInverted: false, slantCorrection: 3 })
    stores.wefaxControlsPending.set(1)
    emit('wefax.state', { syncState: 'Locked', isInverted: false, slantCorrection: 1 } as unknown as WefaxDecoderState)

    expect(stores.wefaxControls.get()).toEqual({ isInverted: false, slantCorrection: 3 })
    expect(stores.wefaxState.get()?.slantCorrection).toBe(1)
  })

  it('leaves the controls alone when only lines arrive', () => {
    const { stores, emit } = setup()
    stores.wefaxControls.set({ isInverted: true, slantCorrection: 2 })
    emit('wefax.lines', { state: { isInverted: false, slantCorrection: 0 }, lines: [] })

    expect(stores.wefaxControls.get()).toEqual({ isInverted: true, slantCorrection: 2 })
  })

  it('caps the WEFAX line history at 140 lines', () => {
    const { stores, emit } = setup()
    const lines = Array.from({ length: 150 }, (_, index) => ({ lineNumber: index }) as unknown as WefaxImageLine)
    emit('wefax.lines', { state: null, lines })

    expect(stores.wefaxLines.get()).toHaveLength(140)
    expect((stores.wefaxLines.get()[0] as unknown as { lineNumber: number }).lineNumber).toBe(10)
  })

  it('stores DroneAware feed state and keeps feed diagnostics newest first', () => {
    const { stores, emit } = setup()
    emit('remote-id.feed.updated', { id: 'droneaware', state: 'Online', snapshotPath: '/api/detections', eventsPath: '/events', acceptedObservations: 3, rejectedObservations: 1 })
    emit('remote-id.feed.diagnostic', { id: 'd1', occurredAtUtc: '2026-12-04T12:00:00Z', severity: 'Warning', code: 'REMOTE_ID_INVALID_POSITION', message: 'bad' })
    emit('remote-id.feed.diagnostic', { id: 'd2', occurredAtUtc: '2026-12-04T12:00:05Z', severity: 'Info', code: 'REMOTE_ID_FEED_CONNECTED', message: 'ok' })

    expect(stores.remoteIdFeedStatus.get()?.acceptedObservations).toBe(3)
    expect(stores.remoteIdFeedDiagnostics.get().map((item) => item.id)).toEqual(['d2', 'd1'])
  })

  it('stores StratoTrace sonde feed state and keeps its diagnostics newest first', () => {
    const { stores, emit } = setup()
    emit('sonde.feed.updated', { id: 'stratotrace-sonde-feed', state: 'Online', baseUrl: 'http://localhost:5158', acceptedFrames: 12, rejectedFrames: 0 })
    emit('sonde.feed.diagnostic', { id: 's1', occurredAtUtc: '2026-12-10T12:00:00Z', severity: 'Info', code: 'SONDE_FEED_CONNECTING', message: 'connecting' })
    emit('sonde.feed.diagnostic', { id: 's2', occurredAtUtc: '2026-12-10T12:00:01Z', severity: 'Info', code: 'SONDE_FEED_CONNECTED', message: 'ok' })

    expect(stores.sondeFeedStatus.get()?.acceptedFrames).toBe(12)
    expect(stores.sondeFeedDiagnostics.get().map((item) => item.id)).toEqual(['s2', 's1'])
  })

  it('pushes spectrum frames to the RF stream, not a React store', () => {
    const { stores, emit } = setup()
    const frame = { bins: [1, 2, 3] }
    emit('spectrum.frame', frame)
    expect(stores.rf.getFrame()).toBe(frame)
  })
})

describe('restartDelayMs', () => {
  it('backs off from 2 s to a 30 s ceiling', () => {
    expect([0, 1, 2, 3, 4, 5, 10].map(restartDelayMs)).toEqual([2000, 4000, 8000, 16000, 30000, 30000, 30000])
  })
})

describe('requestAllSnapshots', () => {
  it('asks for alerts first and carries on past a failing request', async () => {
    const asked: string[] = []
    await requestAllSnapshots(async (method) => {
      asked.push(method)
      if (method === 'GetRecentMessages') throw new Error('hub method failed')
    }, () => true)

    expect(asked[0]).toBe('GetAlerts')
    expect(asked).toContain('GetSettings')
    expect(asked.length).toBeGreaterThan(10)
  })

  it('stops once the connection is gone', async () => {
    const asked: string[] = []
    await requestAllSnapshots(async (method) => {
      asked.push(method)
    }, () => asked.length < 2)

    expect(asked).toEqual(['GetAlerts', 'GetAircraftTracks'])
  })
})
