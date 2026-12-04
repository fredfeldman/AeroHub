import { describe, expect, it, vi } from 'vitest'
import type { AircraftTrack, DecoderSettings } from '../types.ts'
import { createLiveStores } from './liveStores.ts'
import { dropExpired, startTrackExpiry } from './trackExpiry.ts'

const now = Date.parse('2026-12-04T12:00:00Z')

function track(id: string, updatedAtUtc: string) {
  return { aircraftIdentifier: id, updatedAtUtc } as AircraftTrack
}

describe('dropExpired', () => {
  it('drops tracks not heard within the stale timeout and keeps the rest', () => {
    const tracks = [track('GONE', '2026-12-04T11:40:00Z'), track('HERE', '2026-12-04T11:50:00Z')]

    expect(dropExpired(tracks, now, 15).map((item) => item.aircraftIdentifier)).toEqual(['HERE'])
  })

  it('returns the same array when nothing expired', () => {
    const tracks = [track('HERE', '2026-12-04T11:59:00Z')]

    expect(dropExpired(tracks, now, 15)).toBe(tracks)
  })

})

describe('startTrackExpiry', () => {
  it('prunes the stores every 30 s using the configured timeout', () => {
    vi.useFakeTimers()

    try {
      const stores = createLiveStores()
      stores.decoderSettings.set({ staleTrackTimeoutMinutes: 30 } as DecoderSettings)
      stores.aircraftTracks.set([track('SLOW', '2026-12-04T11:40:00Z'), track('GONE', '2026-12-04T11:20:00Z')])
      const stop = startTrackExpiry(stores, () => now)

      vi.advanceTimersByTime(30_000)
      stop()

      expect(stores.aircraftTracks.get().map((item) => item.aircraftIdentifier)).toEqual(['SLOW'])
    } finally {
      vi.useRealTimers()
    }
  })
})
