import type { AircraftTrack, RemoteIdObservation } from '../../types.ts'

// One collator for every sort: localeCompare builds a new one per comparison, and the list is
// re-sorted on every aircraft batch.
const collator = new Intl.Collator()

export function sortAircraftTracks(tracks: AircraftTrack[]) {
  return [...tracks].sort((left, right) => collator.compare(left.callsign ?? left.aircraftIdentifier, right.callsign ?? right.aircraftIdentifier))
}

/**
 * Applies a batch of track updates in one pass: each incoming track replaces any existing
 * track with the same identifier, and the result keeps the list's sort order.
 */
export function mergeAircraftTracks(current: AircraftTrack[], updates: AircraftTrack[]): AircraftTrack[] {
  if (updates.length === 0) {
    return current
  }

  const byId = new Map(current.map((track) => [track.aircraftIdentifier, track]))

  for (const track of updates) {
    byId.set(track.aircraftIdentifier, track)
  }

  return sortAircraftTracks([...byId.values()])
}

export function sortRemoteIdObservations(observations: RemoteIdObservation[]) {
  return [...observations].sort((left, right) => right.receivedAtUtc.localeCompare(left.receivedAtUtc))
}
