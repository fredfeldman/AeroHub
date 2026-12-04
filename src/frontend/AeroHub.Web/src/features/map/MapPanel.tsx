import { useCallback, useEffect, useMemo, useState } from 'react'
import { AIRCRAFT_CLASS_COLORS, ALL_AIRCRAFT_CLASSES, classifyAircraft } from '../aircraft/classify.ts'
import { AircraftListPanel } from '../aircraft/AircraftListPanel.tsx'
import { exportTracksAsCsv, exportTracksAsGeoJson } from '../aircraft/export.ts'
import { AlertBanner } from '../alerts/AlertBanner.tsx'
import { AlertNotificationToggle } from '../alerts/AlertNotificationToggle.tsx'
import { AlertSoundToggle } from '../alerts/AlertSoundToggle.tsx'
import { isEmergencyTrack } from '../alerts/alerts.ts'
import { onNotificationShowAircraft } from '../alerts/notifications.ts'
import { useLiveStores } from '../../realtime/LiveStoresContext.ts'
import { useStore } from '../../realtime/store.ts'
import type { AircraftClass } from '../../types.ts'
import { AircraftMap } from './AircraftMap.tsx'
import './map.css'

/**
 * The live map section. It subscribes to the aircraft and sonde stores itself and owns its
 * filters and selection, so track updates re-render the map, not the whole console.
 */
export function MapPanel() {
  const live = useLiveStores()
  const navaids = useStore(live.navaids)
  const aircraftTracks = useStore(live.aircraftTracks)
  const sondeTracks = useStore(live.sondeTracks)
  const [selectedAircraftId, setSelectedAircraftId] = useState<string | null>(null)
  const [showFlightTrack, setShowFlightTrack] = useState(true)
  const [showRangeRings, setShowRangeRings] = useState(true)
  const [showNavaids, setShowNavaids] = useState(true)
  const [showClustering, setShowClustering] = useState(true)
  const [showLastHourOnly, setShowLastHourOnly] = useState(true)
  const [followSelectedAircraft, setFollowSelectedAircraft] = useState(false)
  const [classFilter, setClassFilter] = useState<AircraftClass[]>(ALL_AIRCRAFT_CLASSES)
  const [positionOnlyFilter, setPositionOnlyFilter] = useState(false)
  const [minAltitudeFilter, setMinAltitudeFilter] = useState('')
  const [maxAltitudeFilter, setMaxAltitudeFilter] = useState('')
  const [nowTick, setNowTick] = useState(() => Date.now())
  const [focusRequest, setFocusRequest] = useState(0)

  const mapTracks = useMemo(() => {
    const cutoff = nowTick - 60 * 60 * 1000
    const minAltitude = minAltitudeFilter === '' ? undefined : Number(minAltitudeFilter)
    const maxAltitude = maxAltitudeFilter === '' ? undefined : Number(maxAltitudeFilter)

    return aircraftTracks.filter((track) => {
      // An aircraft in an emergency is never filtered off the map.
      if (isEmergencyTrack(track)) {
        return true
      }

      if (showLastHourOnly && new Date(track.updatedAtUtc).getTime() < cutoff) {
        return false
      }

      if (!classFilter.includes(classifyAircraft(track))) {
        return false
      }

      if (positionOnlyFilter && (track.latitude == null || track.longitude == null)) {
        return false
      }

      if (minAltitude !== undefined && (track.altitudeFeet === undefined || track.altitudeFeet < minAltitude)) {
        return false
      }

      if (maxAltitude !== undefined && (track.altitudeFeet === undefined || track.altitudeFeet > maxAltitude)) {
        return false
      }

      return true
    })
  }, [aircraftTracks, showLastHourOnly, nowTick, classFilter, positionOnlyFilter, minAltitudeFilter, maxAltitudeFilter])

  useEffect(() => {
    const interval = window.setInterval(() => setNowTick(Date.now()), 30000)
    return () => window.clearInterval(interval)
  }, [])

  // From the alert banner or a desktop notification: select the aircraft and pan to it, even if
  // it was already selected and the map has since moved.
  const showAircraft = useCallback((aircraftIdentifier: string) => {
    setSelectedAircraftId(aircraftIdentifier)
    setFocusRequest((current) => current + 1)
  }, [])

  useEffect(() => onNotificationShowAircraft(showAircraft), [showAircraft])

  function toggleClassFilter(aircraftClass: AircraftClass) {
    setClassFilter((current) =>
      current.includes(aircraftClass) ? current.filter((item) => item !== aircraftClass) : [...current, aircraftClass],
    )
  }

  return (
    <article className="panel map-panel" id="map" aria-label="Live aircraft map">
      <div className="panel-heading">
        <h2>Map</h2>
        <span>
          {mapTracks.filter((track) => track.latitude != null && track.longitude != null).length} positioned / {mapTracks.length} tracks
        </span>
      </div>
      <AlertBanner onShowAircraft={showAircraft} />
      <div className="map-toggles">
        <label className="flight-track-toggle">
          <input type="checkbox" checked={showFlightTrack} onChange={(event) => setShowFlightTrack(event.target.checked)} />
          Show flight track for selected aircraft
        </label>
        <label className="flight-track-toggle">
          <input type="checkbox" checked={showRangeRings} onChange={(event) => setShowRangeRings(event.target.checked)} />
          Show range rings (50 mi intervals)
        </label>
        <label className="flight-track-toggle">
          <input type="checkbox" checked={showNavaids} onChange={(event) => setShowNavaids(event.target.checked)} />
          Show radio navaids ({navaids.length})
        </label>
        <label className="flight-track-toggle">
          <input type="checkbox" checked={showClustering} onChange={(event) => setShowClustering(event.target.checked)} />
          Cluster markers when zoomed out
        </label>
        <label className="flight-track-toggle">
          <input type="checkbox" checked={showLastHourOnly} onChange={(event) => setShowLastHourOnly(event.target.checked)} />
          Only show last hour of traffic
        </label>
        <label className="flight-track-toggle">
          <input type="checkbox" checked={followSelectedAircraft} onChange={(event) => setFollowSelectedAircraft(event.target.checked)} />
          Follow selected aircraft
        </label>
        <label className="flight-track-toggle">
          <input type="checkbox" checked={positionOnlyFilter} onChange={(event) => setPositionOnlyFilter(event.target.checked)} />
          Position only
        </label>
        <AlertNotificationToggle />
        <AlertSoundToggle />
      </div>
      <div className="map-filters">
        <div className="map-class-filters" aria-label="Filter by aircraft class">
          {ALL_AIRCRAFT_CLASSES.map((aircraftClass) => (
            <label key={aircraftClass} className="map-class-filter-toggle">
              <input
                type="checkbox"
                checked={classFilter.includes(aircraftClass)}
                onChange={() => toggleClassFilter(aircraftClass)}
              />
              <span className="aircraft-class-dot" style={{ backgroundColor: AIRCRAFT_CLASS_COLORS[aircraftClass] }} />
              {aircraftClass}
            </label>
          ))}
        </div>
        <label className="map-altitude-filter">
          Alt min (ft)
          <input type="number" value={minAltitudeFilter} onChange={(event) => setMinAltitudeFilter(event.target.value)} placeholder="0" />
        </label>
        <label className="map-altitude-filter">
          Alt max (ft)
          <input type="number" value={maxAltitudeFilter} onChange={(event) => setMaxAltitudeFilter(event.target.value)} placeholder="45000" />
        </label>
        <button className="action compact-action" type="button" onClick={() => exportTracksAsCsv(mapTracks)}>
          Export (CSV)
        </button>
        <button className="action compact-action" type="button" onClick={() => exportTracksAsGeoJson(mapTracks)}>
          Export (GeoJSON)
        </button>
      </div>
      <div className="map-panel-body">
        <AircraftMap
          tracks={mapTracks}
          sondes={sondeTracks}
          navaids={navaids}
          selectedAircraftId={selectedAircraftId}
          onSelectAircraft={setSelectedAircraftId}
          showFlightTrack={showFlightTrack}
          showRangeRings={showRangeRings}
          showNavaids={showNavaids}
          showClustering={showClustering}
          followSelectedAircraft={followSelectedAircraft}
          focusRequest={focusRequest}
        />
        <AircraftListPanel tracks={mapTracks} selectedAircraftId={selectedAircraftId} onSelectAircraft={setSelectedAircraftId} />
      </div>
    </article>
  )
}
