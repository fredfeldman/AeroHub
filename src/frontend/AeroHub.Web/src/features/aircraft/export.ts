import { toCsv } from '../../lib/csv.ts'
import type { AircraftTrack } from '../../types.ts'
import { classifyAircraft } from './classify.ts'

export function buildTracksCsv(tracks: AircraftTrack[]): string {
  const header = ['hex', 'callsign', 'registration', 'type', 'class', 'latitude', 'longitude', 'altitudeFeet', 'groundSpeedKnots', 'trackDegrees', 'updatedAtUtc']
  const rows = tracks.map((track) => [
    track.aircraftIdentifier,
    track.callsign,
    track.registration,
    track.aircraftType,
    classifyAircraft(track),
    track.latitude,
    track.longitude,
    track.altitudeFeet,
    track.groundSpeedKnots,
    track.trackDegrees,
    track.updatedAtUtc,
  ])

  return toCsv([header, ...rows])
}

export function exportTracksAsCsv(tracks: AircraftTrack[]) {
  const csv = buildTracksCsv(tracks)
  downloadBlob(new Blob([csv], { type: 'text/csv;charset=utf-8;' }), 'csv')
}

export function exportTracksAsGeoJson(tracks: AircraftTrack[]) {
  const geojson = {
    type: 'FeatureCollection',
    features: tracks
      .filter((track) => track.latitude != null && track.longitude != null)
      .map((track) => ({
        type: 'Feature',
        geometry: {
          type: 'Point',
          coordinates: [track.longitude!, track.latitude!, track.altitudeFeet ? Math.round(track.altitudeFeet * 0.3048) : 0],
        },
        properties: {
          hex: track.aircraftIdentifier,
          callsign: track.callsign ?? null,
          registration: track.registration ?? null,
          aircraftType: track.aircraftType ?? null,
          aircraftClass: classifyAircraft(track),
          altitudeFeet: track.altitudeFeet ?? null,
          groundSpeedKnots: track.groundSpeedKnots ?? null,
          trackDegrees: track.trackDegrees ?? null,
          sourceId: track.sourceId,
          sourceType: track.sourceType,
          updatedAtUtc: track.updatedAtUtc,
        },
      })),
  }
  downloadBlob(new Blob([JSON.stringify(geojson, null, 2)], { type: 'application/geo+json;charset=utf-8;' }), 'geojson')
}

/** How long a download's object URL is kept; long enough for any browser to start reading it. */
const REVOKE_AFTER_MS = 60_000

function downloadBlob(blob: Blob, extension: string) {
  const url = URL.createObjectURL(blob)
  const link = document.createElement('a')
  link.href = url
  link.download = `aerohub-aircraft-${new Date().toISOString().replace(/[:.]/g, '-')}.${extension}`
  link.click()
  // Firefox and Safari start the download after click() returns; revoking the URL straight
  // away can cancel it.
  setTimeout(() => URL.revokeObjectURL(url), REVOKE_AFTER_MS)
}
