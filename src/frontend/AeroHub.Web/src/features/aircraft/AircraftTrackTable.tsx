import { formatCoordinate, formatTime } from '../../lib/format.ts'
import type { AircraftTrack } from '../../types.ts'
import { describeEmitterCategory } from './emitterCategories.ts'
import './aircraft.css'

export function AircraftTrackTable({ tracks, isLoading }: { tracks: AircraftTrack[]; isLoading: boolean }) {
  if (tracks.length === 0) {
    return <p className="empty-state">{isLoading ? 'Loading aircraft tracks\u2026' : 'Start the ADS-B import to create aircraft tracks.'}</p>
  }

  return (
    <div className="aircraft-table" aria-label="Aircraft tracks">
      {tracks.map((track) => (
        <div key={track.aircraftIdentifier} className={track.isStale ? 'aircraft-row stale' : 'aircraft-row'}>
          <strong>
            {track.callsign ?? track.aircraftIdentifier}
            {track.isStale ? <span className="stale-badge">STALE</span> : null}
          </strong>
          <span>{track.aircraftIdentifier} / {track.confidence} / {track.sourceType}</span>
          <span>{track.registration ?? 'Unregistered'} / {track.aircraftType ?? describeEmitterCategory(track.emitterCategory)}</span>
          <span>{formatCoordinate(track.latitude, track.longitude)} / {track.altitudeFeet?.toLocaleString() ?? 'n/a'} ft</span>
          <span>{track.groundSpeedKnots?.toFixed(0) ?? 'n/a'} kt / {track.trackDegrees?.toFixed(0) ?? 'n/a'} deg</span>
          <small>{track.provenance.path} / {track.provenance.sourceApp ?? 'unknown app'} / {track.correlationGroupId} / updated {formatTime(track.updatedAtUtc)}</small>
        </div>
      ))}
    </div>
  )
}
