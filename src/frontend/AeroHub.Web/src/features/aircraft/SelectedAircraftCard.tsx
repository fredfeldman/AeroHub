import type { AircraftPhotoInfo, AircraftTrack } from '../../types.ts'
import { AIRCRAFT_CLASS_COLORS, classifyAircraft } from './classify.ts'
import { describeEmitterCategory } from './emitterCategories.ts'

export function SelectedAircraftCard({
  track,
  photo,
  photoState,
}: {
  track: AircraftTrack
  photo: AircraftPhotoInfo | null
  photoState: 'idle' | 'loading' | 'not-found'
}) {
  const aircraftClass = classifyAircraft(track)

  return (
    <div className="selected-aircraft-card" aria-label="Selected aircraft detail">
      <div className="selected-aircraft-photo">
        {photoState === 'loading' ? (
          <span className="empty-state">{'Loading photo\u2026'}</span>
        ) : photo ? (
          <a href={photo.sourceLink ?? undefined} target="_blank" rel="noreferrer">
            <img src={photo.thumbnailUrl} alt={track.registration ?? track.aircraftIdentifier} />
          </a>
        ) : (
          <span className="empty-state">No photo available</span>
        )}
        {photo?.photographerName ? <small className="photo-credit">Photo: {photo.photographerName} / planespotters.net</small> : null}
      </div>
      <div className="selected-aircraft-details">
        <strong>{track.callsign ?? track.aircraftIdentifier}</strong>
        <span className="aircraft-class-badge" style={{ backgroundColor: AIRCRAFT_CLASS_COLORS[aircraftClass] }}>
          {aircraftClass}
        </span>
        <span>{track.registration ?? 'Unregistered'} / {track.aircraftType ?? describeEmitterCategory(track.emitterCategory)}</span>
        <span>{track.operatorName ?? 'Unknown operator'}</span>
        <span>Source: <strong>{track.sourceId}</strong> ({track.sourceType})</span>
      </div>
    </div>
  )
}
