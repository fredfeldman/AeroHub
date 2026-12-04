import L from 'leaflet'

export const MAX_TRACK_HISTORY_POINTS = 300

const MINIMUM_TRACK_HISTORY_POINT_METERS = 25

export type TrackHistoryEntry = { point: L.LatLng; atUtc: number }

export function recordTrackHistory(
  history: Map<string, TrackHistoryEntry[]>,
  aircraftIdentifier: string,
  latitude: number,
  longitude: number,
  atUtc: number,
) {
  const entries = history.get(aircraftIdentifier) ?? []
  const nextPoint = L.latLng(latitude, longitude)
  const lastEntry = entries[entries.length - 1]

  if (lastEntry && lastEntry.point.distanceTo(nextPoint) < MINIMUM_TRACK_HISTORY_POINT_METERS) {
    return
  }

  entries.push({ point: nextPoint, atUtc })

  if (entries.length > MAX_TRACK_HISTORY_POINTS) {
    entries.shift()
  }

  history.set(aircraftIdentifier, entries)
}
