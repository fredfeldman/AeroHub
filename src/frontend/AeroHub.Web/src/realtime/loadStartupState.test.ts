import { afterEach, describe, expect, it, vi } from 'vitest'
import type { AircraftTrack } from '../types.ts'
import { createLiveStores } from './liveStores.ts'
import { loadStartupState } from './loadStartupState.ts'

function respond(routes: Record<string, unknown>, onFetch?: () => void) {
  vi.stubGlobal('fetch', async (input: string) => {
    onFetch?.()
    const path = input.split('?')[0]
    return path in routes
      ? new Response(JSON.stringify(routes[path]), { status: 200 })
      : new Response('', { status: 404 })
  })
}

const health = { serviceName: 'AeroHub.Api', status: 'ok' }
const track = (id: string, updatedAtUtc: string) => ({ aircraftIdentifier: id, updatedAtUtc }) as unknown as AircraftTrack

describe('loadStartupState', () => {
  afterEach(() => vi.unstubAllGlobals())

  it('leaves a store alone that the hub updated while the requests were in flight', async () => {
    const live = createLiveStores()
    const fromHub = [track('NEWER1', '2026-12-04T12:00:10Z')]
    // The hub's snapshot lands while the HTTP requests are still out.
    respond({ '/api/health': health, '/api/aircraft': [track('OLDER1', '2026-12-04T12:00:00Z')], '/api/navaids': [] }, () => live.aircraftTracks.set(fromHub))

    await loadStartupState(live, new AbortController().signal)

    expect(live.aircraftTracks.get()).toBe(fromHub)
  })

  it('keeps what a store already shows when its request fails', async () => {
    const live = createLiveStores()
    const shown = [{ id: 'VOR1' }] as never
    live.navaids.set(shown)
    respond({ '/api/health': health })

    await loadStartupState(live, new AbortController().signal)

    expect(live.navaids.get()).toBe(shown)
  })

  it('fills untouched stores from the responses', async () => {
    const live = createLiveStores()
    respond({ '/api/health': health, '/api/aircraft': [track('A1B2C3', '2026-12-04T12:00:00Z')] })

    await loadStartupState(live, new AbortController().signal)

    expect(live.aircraftTracks.get().map((item) => item.aircraftIdentifier)).toEqual(['A1B2C3'])
  })
})
