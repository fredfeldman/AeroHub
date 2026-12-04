import { memo, useEffect, useState } from 'react'
import { formatTime } from '../../lib/format.ts'
import { isEmergencyTrack } from '../alerts/alerts.ts'
import type { AircraftPhotoInfo, AircraftTrack } from '../../types.ts'
import { SelectedAircraftCard } from './SelectedAircraftCard.tsx'
import { AIRCRAFT_CLASS_COLORS, classifyAircraft } from './classify.ts'
import { describeEmitterCategory } from './emitterCategories.ts'
import './aircraft.css'

export function AircraftListPanel({
  tracks,
  selectedAircraftId,
  onSelectAircraft,
}: {
  tracks: AircraftTrack[]
  selectedAircraftId: string | null
  onSelectAircraft: (aircraftIdentifier: string) => void
}) {
  const [photo, setPhoto] = useState<AircraftPhotoInfo | null>(null)
  const [photoState, setPhotoState] = useState<'idle' | 'loading' | 'not-found'>('idle')
  // The store keeps the list sorted (sortAircraftTracks); filtering keeps that order.
  const sortedTracks = tracks
  const selectedTrack = sortedTracks.find((track) => track.aircraftIdentifier === selectedAircraftId)

  useEffect(() => {
    // Photos exist only for ICAO hex addresses; Remote ID, sonde and navaid ids are never looked up.
    if (!selectedAircraftId || !/^[0-9a-f]{6}$/i.test(selectedAircraftId)) {
      setPhoto(null)
      setPhotoState('idle')
      return
    }

    let cancelled = false
    setPhoto(null)
    setPhotoState('loading')

    async function loadPhoto() {
      try {
        const response = await fetch(`/api/aircraft/${encodeURIComponent(selectedAircraftId ?? '')}/photo`)

        if (cancelled) {
          return
        }

        if (!response.ok) {
          setPhotoState('not-found')
          return
        }

        setPhoto((await response.json()) as AircraftPhotoInfo)
        setPhotoState('idle')
      } catch {
        if (!cancelled) {
          setPhotoState('not-found')
        }
      }
    }

    void loadPhoto()

    return () => {
      cancelled = true
    }
  }, [selectedAircraftId])

  if (sortedTracks.length === 0) {
    return (
      <div className="aircraft-list-panel-wrapper">
        <p className="empty-state">No aircraft tracks yet.</p>
      </div>
    )
  }

  return (
    <div className="aircraft-list-panel-wrapper">
      {selectedTrack ? <SelectedAircraftCard track={selectedTrack} photo={photo} photoState={photoState} /> : null}
      <ol className="aircraft-list-panel" aria-label="Aircraft list">
        {sortedTracks.map((track) => (
          <AircraftListRow
            key={track.aircraftIdentifier}
            track={track}
            isSelected={track.aircraftIdentifier === selectedAircraftId}
            onSelectAircraft={onSelectAircraft}
          />
        ))}
      </ol>
    </div>
  )
}

/**
 * One row. Memoized: a batch replaces only the tracks that changed, so the other rows keep
 * their objects and skip re-rendering (several times a second with hundreds of aircraft).
 */
const AircraftListRow = memo(function AircraftListRow({
  track,
  isSelected,
  onSelectAircraft,
}: {
  track: AircraftTrack
  isSelected: boolean
  onSelectAircraft: (aircraftIdentifier: string) => void
}) {
  const aircraftClass = classifyAircraft(track)

  return (
    <li>
      <button
        type="button"
        className={isSelected ? 'aircraft-list-item selected' : 'aircraft-list-item'}
        onClick={() => onSelectAircraft(track.aircraftIdentifier)}
      >
        <div className="aircraft-list-item-heading">
          <span
            className="aircraft-class-dot"
            style={{ backgroundColor: AIRCRAFT_CLASS_COLORS[aircraftClass] }}
            title={aircraftClass}
            aria-label={`${aircraftClass} aircraft`}
          />
          <strong>{track.callsign ?? track.aircraftIdentifier}</strong>
          {track.isStale ? <span className="stale-badge">STALE</span> : null}
          {isEmergencyTrack(track) ? <span className="emergency-badge">EMERGENCY {track.squawk ?? track.emergency?.toUpperCase()}</span> : null}
        </div>
        <span>{track.registration ?? 'Unregistered'} / {track.aircraftType ?? describeEmitterCategory(track.emitterCategory)}</span>
        <span>
          {track.aircraftIdentifier} / {track.confidence} /{track.squawk ? ` squawk ${track.squawk} /` : ''}{' '}
          <span className="aircraft-class-label" style={{ color: AIRCRAFT_CLASS_COLORS[aircraftClass] }}>
            {aircraftClass}
          </span>{' '}
          / <span className="source-badge">{track.sourceId}</span>
        </span>
        <span>
          {track.altitudeFeet?.toLocaleString() ?? 'n/a'} ft / {track.groundSpeedKnots?.toFixed(0) ?? 'n/a'} kt / {track.trackDegrees?.toFixed(0) ?? 'n/a'} deg
        </span>
        <small>updated {formatTime(track.updatedAtUtc)}</small>
      </button>
    </li>
  )
})
