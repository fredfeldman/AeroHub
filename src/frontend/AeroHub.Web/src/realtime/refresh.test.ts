import { afterEach, describe, expect, it, vi } from 'vitest'
import type { AircraftTrack } from '../types.ts'
import { createLiveStores } from './liveStores.ts'
import { refresh } from './refresh.ts'

const track = (id: string, updatedAtUtc: string) => ({ aircraftIdentifier: id, updatedAtUtc }) as unknown as AircraftTrack

describe('refresh.aircraftTracks', () => {
  afterEach(() => vi.unstubAllGlobals())

  it('keeps tracks the hub changed or added while the request was in flight, and takes the rest from the response', async () => {
    const live = createLiveStores()
    const unchanged = track('AAA111', '2026-12-04T12:00:00Z')
    const gone = track('BBB222', '2026-12-04T12:00:00Z')
    const changing = track('CCC333', '2026-12-04T12:00:00Z')
    live.aircraftTracks.set([unchanged, gone, changing])

    const fromHub = track('CCC333', '2026-12-04T12:00:09Z')
    const arrived = track('DDD444', '2026-12-04T12:00:09Z')
    const fromServer = track('AAA111', '2026-12-04T12:00:05Z')

    vi.stubGlobal('fetch', async () => {
      // A hub batch lands while the GET is out.
      live.aircraftTracks.set((current) => [...current.filter((item) => item.aircraftIdentifier !== 'CCC333'), fromHub, arrived])
      return new Response(JSON.stringify([fromServer, track('CCC333', '2026-12-04T12:00:01Z')]), { status: 200 })
    })

    await refresh.aircraftTracks(live)

    const byId = new Map(live.aircraftTracks.get().map((item) => [item.aircraftIdentifier, item]))
    expect([...byId.keys()].sort()).toEqual(['AAA111', 'CCC333', 'DDD444'])
    expect(byId.get('AAA111')).toEqual(fromServer) // parsed from the response, so equal rather than the same object
    expect(byId.get('CCC333')).toBe(fromHub)
    expect(byId.get('DDD444')).toBe(arrived)
  })

  it('leaves the list alone when the request fails', async () => {
    const live = createLiveStores()
    const shown = [track('AAA111', '2026-12-04T12:00:00Z')]
    live.aircraftTracks.set(shown)
    vi.stubGlobal('fetch', async () => new Response('', { status: 500 }))

    await refresh.aircraftTracks(live)

    expect(live.aircraftTracks.get()).toBe(shown)
  })
})
