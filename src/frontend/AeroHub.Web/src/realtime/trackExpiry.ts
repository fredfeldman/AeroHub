import type { LiveStores } from './liveStores.ts'

/** The backend's default stale-track timeout, used until settings have loaded. */
const DEFAULT_STALE_MINUTES = 15

const EXPIRY_CHECK_MS = 30_000

/**
 * Drops items not updated within the stale timeout, the same rule the backend uses to forget
 * a track. Returns the same array when nothing expired, so stores don't re-render.
 */
export function dropExpired<T extends { updatedAtUtc: string }>(items: T[], nowMs: number, staleMinutes: number): T[] {
  const cutoff = nowMs - staleMinutes * 60_000
  const kept = items.filter((item) => {
    const updatedAt = Date.parse(item.updatedAtUtc)
    return Number.isNaN(updatedAt) || updatedAt >= cutoff
  })

  return kept.length === items.length ? items : kept
}

/**
 * The backend only sends updates, never removals, so an aircraft that flies out of range
 * would otherwise stay in the console (and, if it was squawking 7700, on the map past every
 * filter) for the rest of the session. Returns a stop function.
 */
export function startTrackExpiry(stores: Pick<LiveStores, 'aircraftTracks' | 'sondeTracks' | 'decoderSettings'>, now: () => number = Date.now): () => void {
  const expire = () => {
    const configured = stores.decoderSettings.get()?.staleTrackTimeoutMinutes
    const staleMinutes = configured !== undefined && configured > 0 ? configured : DEFAULT_STALE_MINUTES
    const nowMs = now()
    stores.aircraftTracks.set((current) => dropExpired(current, nowMs, staleMinutes))
    stores.sondeTracks.set((current) => dropExpired(current, nowMs, staleMinutes))
  }

  const handle = setInterval(expire, EXPIRY_CHECK_MS)
  return () => clearInterval(handle)
}
