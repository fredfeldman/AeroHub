import L from 'leaflet'
import { useCallback, useEffect, useRef, useState } from 'react'
import { copyToClipboard } from '../../lib/clipboard.ts'
import { escapeHtml } from '../../lib/escapeHtml.ts'
import { formatAge, formatTime } from '../../lib/format.ts'
import { ALLEN_TX_CENTER, bearingDegreesFromCenter, distanceMilesFromCenter, MILES_TO_METERS } from '../../lib/geo.ts'
import type { AircraftTrack, Navaid, SondeTrack } from '../../types.ts'
import { classifyAircraft } from '../aircraft/classify.ts'
import { describeEmitterCategory } from '../aircraft/emitterCategories.ts'
import { getAircraftIcon, getClusterIcon, getNavaidIcon, getSondeIcon } from './icons.ts'
import { recordTrackHistory, type TrackHistoryEntry } from './trackHistory.ts'

const RANGE_RING_MILES = [50, 100, 150, 200]

const MAP_VIEW_STORAGE_KEY = 'aerohub-map-view'

export function AircraftMap({
  tracks,
  sondes = [],
  navaids = [],
  selectedAircraftId,
  onSelectAircraft,
  showFlightTrack,
  showRangeRings,
  showNavaids,
  showClustering = true,
  followSelectedAircraft,
}: {
  tracks: AircraftTrack[]
  sondes?: SondeTrack[]
  navaids?: Navaid[]
  selectedAircraftId: string | null
  onSelectAircraft: (identifier: string) => void
  showFlightTrack: boolean
  showRangeRings: boolean
  showNavaids: boolean
  showClustering?: boolean
  followSelectedAircraft: boolean
}) {
  const containerRef = useRef<HTMLDivElement | null>(null)
  const mapRef = useRef<L.Map | null>(null)
  const markersRef = useRef<Map<string, L.Marker>>(new Map())
  const historyRef = useRef<Map<string, TrackHistoryEntry[]>>(new Map())
  const trackLineRef = useRef<L.Polyline | null>(null)
  const rangeRingsRef = useRef<L.LayerGroup | null>(null)
  const playbackMarkerRef = useRef<L.CircleMarker | null>(null)
  const [playbackMinutesAgo, setPlaybackMinutesAgo] = useState(0)

  useEffect(() => {
    setPlaybackMinutesAgo(0)
  }, [selectedAircraftId])

  useEffect(() => {
    if (!containerRef.current || mapRef.current) {
      return
    }

    let initialCenter: [number, number] = ALLEN_TX_CENTER
    let initialZoom = 9

    try {
      const savedView = localStorage.getItem(MAP_VIEW_STORAGE_KEY)

      if (savedView) {
        const parsed = JSON.parse(savedView) as { lat: number; lng: number; zoom: number }
        initialCenter = [parsed.lat, parsed.lng]
        initialZoom = parsed.zoom
      }
    } catch {
      // Ignore a corrupt/unavailable saved view and fall back to the default center.
    }

    const map = L.map(containerRef.current, {
      center: initialCenter,
      zoom: initialZoom,
    })

    L.tileLayer('https://{s}.tile.openstreetmap.org/{z}/{x}/{y}.png', {
      attribution: '&copy; OpenStreetMap contributors',
      maxZoom: 19,
    }).addTo(map)

    map.on('moveend zoomend', () => {
      const center = map.getCenter()

      try {
        localStorage.setItem(MAP_VIEW_STORAGE_KEY, JSON.stringify({ lat: center.lat, lng: center.lng, zoom: map.getZoom() }))
      } catch {
        // Best-effort persistence; ignore storage failures (e.g. private browsing quotas).
      }
    })

    mapRef.current = map

    const resizeObserver = new ResizeObserver(() => map.invalidateSize())
    resizeObserver.observe(containerRef.current)

    return () => {
      resizeObserver.disconnect()
      map.remove()
      mapRef.current = null
    }
  }, [])

  useEffect(() => {
    // Popup "Copy hex" buttons carry the id in a data attribute; a delegated listener
    // avoids inline onclick handlers that would execute identifier text as script.
    const container = containerRef.current

    if (!container) {
      return
    }

    const handleClick = (event: MouseEvent) => {
      const button = (event.target as Element | null)?.closest<HTMLElement>('[data-copy-hex]')

      if (button?.dataset.copyHex) {
        void copyToClipboard(button.dataset.copyHex)
      }
    }

    container.addEventListener('click', handleClick)

    return () => {
      container.removeEventListener('click', handleClick)
    }
  }, [])

  useEffect(() => {
    const map = mapRef.current

    if (!map) {
      return
    }

    if (rangeRingsRef.current) {
      rangeRingsRef.current.remove()
      rangeRingsRef.current = null
    }

    if (!showRangeRings) {
      return
    }

    const group = L.layerGroup()

    for (const miles of RANGE_RING_MILES) {
      L.circle(ALLEN_TX_CENTER, {
        radius: miles * MILES_TO_METERS,
        color: '#4b6d75',
        weight: 1,
        fill: false,
        dashArray: '4 6',
        interactive: false,
      }).addTo(group)

      const labelPoint = L.latLng(ALLEN_TX_CENTER[0] + miles / 69, ALLEN_TX_CENTER[1])
      L.marker(labelPoint, {
        icon: L.divIcon({
          className: 'range-ring-label',
          html: `${miles} mi`,
          iconSize: [0, 0],
        }),
        interactive: false,
      }).addTo(group)
    }

    group.addTo(map)
    rangeRingsRef.current = group
  }, [showRangeRings])

  const redrawTrail = useCallback(() => {
    const map = mapRef.current

    if (!map) {
      return
    }

    if (trackLineRef.current) {
      trackLineRef.current.remove()
      trackLineRef.current = null
    }

    if (!showFlightTrack || !selectedAircraftId) {
      return
    }

    const history = historyRef.current.get(selectedAircraftId)

    if (!history || history.length < 2) {
      return
    }

    trackLineRef.current = L.polyline(
      history.map((entry) => entry.point),
      {
        color: '#9be7c0',
        weight: 2,
        opacity: 0.85,
        dashArray: '5 6',
      },
    ).addTo(map)
  }, [showFlightTrack, selectedAircraftId])

  const redrawPlaybackMarker = useCallback(() => {
    const map = mapRef.current

    if (playbackMarkerRef.current) {
      playbackMarkerRef.current.remove()
      playbackMarkerRef.current = null
    }

    if (!map || !selectedAircraftId || playbackMinutesAgo <= 0) {
      return
    }

    const history = historyRef.current.get(selectedAircraftId)

    if (!history || history.length === 0) {
      return
    }

    const targetTime = Date.now() - playbackMinutesAgo * 60000
    const entry = [...history].reverse().find((item) => item.atUtc <= targetTime) ?? history[0]

    playbackMarkerRef.current = L.circleMarker(entry.point, {
      radius: 7,
      color: '#e5c07b',
      weight: 2,
      fillColor: '#e5c07b',
      fillOpacity: 0.6,
    })
      .bindTooltip(`${playbackMinutesAgo} min ago (${new Date(entry.atUtc).toLocaleTimeString()})`, { permanent: true, direction: 'top' })
      .addTo(map)
  }, [selectedAircraftId, playbackMinutesAgo])

  useEffect(() => {
    const map = mapRef.current

    if (!map) {
      return
    }

    const seenIds = new Set<string>()
    const zoom = map.getZoom()
    const validTracks = tracks.filter((track) => track.latitude != null && track.longitude != null)
    const enableClustering = showClustering && zoom < 9 && validTracks.length > 3

    const renderAircraftMarker = (track: AircraftTrack) => {
      seenIds.add(track.aircraftIdentifier)
      const isSelected = track.aircraftIdentifier === selectedAircraftId
      const label = track.callsign ?? track.aircraftIdentifier
      const distance = distanceMilesFromCenter(track.latitude!, track.longitude!)
      const bearing = bearingDegreesFromCenter(track.latitude!, track.longitude!)
      const sourceLabel = track.provenance?.sourceName ?? track.sourceType ?? track.sourceId
      const popupHtml = `<strong>${escapeHtml(label)}</strong> <span class="source-badge">${escapeHtml(track.sourceId)}</span><br />${escapeHtml(track.registration ?? 'Unregistered')} / ${escapeHtml(track.aircraftType ?? describeEmitterCategory(track.emitterCategory))}<br />${escapeHtml(track.aircraftIdentifier)} / ${escapeHtml(track.confidence)} / ${escapeHtml(classifyAircraft(track))}<br />Source: <em>${escapeHtml(sourceLabel)}</em><br />${track.altitudeFeet?.toLocaleString() ?? 'n/a'} ft / ${track.groundSpeedKnots?.toFixed(0) ?? 'n/a'} kt / ${track.trackDegrees?.toFixed(0) ?? 'n/a'}\u00b0<br />${distance.toFixed(0)} mi @ ${bearing.toFixed(0)}\u00b0 from center<br />${formatAge(track.updatedAtUtc)} (updated ${formatTime(track.updatedAtUtc)})<br /><button type="button" data-copy-hex="${escapeHtml(track.aircraftIdentifier)}">Copy hex</button>`
      const icon = getAircraftIcon(track, isSelected)
      const existing = markersRef.current.get(track.aircraftIdentifier)

      recordTrackHistory(historyRef.current, track.aircraftIdentifier, track.latitude!, track.longitude!, new Date(track.updatedAtUtc).getTime())

      if (existing) {
        existing.setLatLng([track.latitude!, track.longitude!])
        existing.setPopupContent(popupHtml)
        existing.setOpacity(track.isStale ? 0.45 : 1)
        existing.setIcon(icon)
        existing.setZIndexOffset(isSelected ? 1000 : 0)
      } else {
        const marker = L.marker([track.latitude!, track.longitude!], { icon, opacity: track.isStale ? 0.45 : 1, zIndexOffset: isSelected ? 1000 : 0 })
          .bindPopup(popupHtml)
          .on('click', () => onSelectAircraft(track.aircraftIdentifier))
          .addTo(map)
        markersRef.current.set(track.aircraftIdentifier, marker)
      }
    }

    if (enableClustering) {
      type TrackCluster = {
        tracks: AircraftTrack[]
        centerLat: number
        centerLon: number
        containerPoint: L.Point
      }

      const clusters: TrackCluster[] = []
      const CLUSTER_RADIUS_PX = 50

      for (const track of validTracks) {
        const point = map.latLngToContainerPoint([track.latitude!, track.longitude!])
        let assigned = false

        for (const cluster of clusters) {
          if (point.distanceTo(cluster.containerPoint) < CLUSTER_RADIUS_PX) {
            cluster.tracks.push(track)
            cluster.centerLat = cluster.tracks.reduce((sum, item) => sum + item.latitude!, 0) / cluster.tracks.length
            cluster.centerLon = cluster.tracks.reduce((sum, item) => sum + item.longitude!, 0) / cluster.tracks.length
            cluster.containerPoint = map.latLngToContainerPoint([cluster.centerLat, cluster.centerLon])
            assigned = true
            break
          }
        }

        if (!assigned) {
          clusters.push({
            tracks: [track],
            centerLat: track.latitude!,
            centerLon: track.longitude!,
            containerPoint: point,
          })
        }
      }

      for (const cluster of clusters) {
        if (cluster.tracks.length === 1) {
          renderAircraftMarker(cluster.tracks[0])
        } else {
          const clusterId = `cluster-${cluster.tracks.map((item) => item.aircraftIdentifier).sort().join('-')}`
          seenIds.add(clusterId)
          const containsSelected = Boolean(selectedAircraftId && cluster.tracks.some((item) => item.aircraftIdentifier === selectedAircraftId))
          const icon = getClusterIcon(cluster.tracks.length, containsSelected)
          const popupHtml = `<strong>Group of ${cluster.tracks.length} aircraft</strong><br />${cluster.tracks.map((item) => escapeHtml(item.callsign ?? item.aircraftIdentifier)).slice(0, 5).join(', ')}${cluster.tracks.length > 5 ? '\u2026' : ''}`
          const existing = markersRef.current.get(clusterId)

          for (const track of cluster.tracks) {
            recordTrackHistory(historyRef.current, track.aircraftIdentifier, track.latitude!, track.longitude!, new Date(track.updatedAtUtc).getTime())
          }

          if (existing) {
            existing.setLatLng([cluster.centerLat, cluster.centerLon])
            existing.setPopupContent(popupHtml)
            existing.setIcon(icon)
            existing.setZIndexOffset(containsSelected ? 1000 : 100)
          } else {
            const marker = L.marker([cluster.centerLat, cluster.centerLon], { icon, zIndexOffset: containsSelected ? 1000 : 100 })
              .bindPopup(popupHtml)
              .on('click', () => {
                map.setView([cluster.centerLat, cluster.centerLon], zoom + 2)
              })
              .addTo(map)
            markersRef.current.set(clusterId, marker)
          }
        }
      }
    } else {
      for (const track of validTracks) {
        renderAircraftMarker(track)
      }
    }

    for (const sonde of sondes) {
      if (sonde.latitude == null || sonde.longitude == null) {
        continue
      }

      const id = `sonde-${sonde.serial}`
      seenIds.add(id)
      const isSelected = id === selectedAircraftId
      const distance = distanceMilesFromCenter(sonde.latitude, sonde.longitude)
      const bearing = bearingDegreesFromCenter(sonde.latitude, sonde.longitude)
      const altFt = sonde.altitudeMeters ? Math.round(sonde.altitudeMeters * 3.28084) : undefined
      const popupHtml = `<strong>🎈 RadioSonde ${escapeHtml(sonde.serial)}</strong><br />Type: ${escapeHtml(sonde.sondeType ?? 'Unknown')}<br />Alt: ${sonde.altitudeMeters?.toLocaleString() ?? 'n/a'} m (${altFt?.toLocaleString() ?? 'n/a'} ft)<br />Ascent: ${sonde.ascentRateMetersPerSecond != null ? (sonde.ascentRateMetersPerSecond > 0 ? '+' : '') + sonde.ascentRateMetersPerSecond.toFixed(1) + ' m/s' : 'n/a'}<br />PTU: ${sonde.temperatureCelsius?.toFixed(1) ?? 'n/a'} \u00b0C / ${sonde.humidityPercent?.toFixed(1) ?? 'n/a'} % RH / ${sonde.pressureHpa?.toFixed(1) ?? 'n/a'} hPa<br />Freq: ${sonde.frequencyMHz?.toFixed(3) ?? 'n/a'} MHz | Frame ${sonde.frameSequence ?? 'n/a'}<br />${distance.toFixed(0)} mi @ ${bearing.toFixed(0)}\u00b0 from center<br />${formatAge(sonde.updatedAtUtc)} (updated ${formatTime(sonde.updatedAtUtc)})`
      const icon = getSondeIcon(sonde, isSelected)
      const existing = markersRef.current.get(id)

      recordTrackHistory(historyRef.current, id, sonde.latitude, sonde.longitude, new Date(sonde.updatedAtUtc).getTime())

      if (existing) {
        existing.setLatLng([sonde.latitude, sonde.longitude])
        existing.setPopupContent(popupHtml)
        existing.setOpacity(sonde.isStale ? 0.45 : 1)
        existing.setIcon(icon)
        existing.setZIndexOffset(isSelected ? 1000 : 0)
      } else {
        const marker = L.marker([sonde.latitude, sonde.longitude], { icon, opacity: sonde.isStale ? 0.45 : 1, zIndexOffset: isSelected ? 1000 : 0 })
          .bindPopup(popupHtml)
          .on('click', () => onSelectAircraft(id))
          .addTo(map)
        markersRef.current.set(id, marker)
      }
    }

    if (showNavaids) {
      for (const navaid of navaids) {
        const id = `navaid-${navaid.identifier}`
        seenIds.add(id)
        const isSelected = id === selectedAircraftId
        const popupHtml = `<strong>📡 ${escapeHtml(navaid.identifier)} &mdash; ${escapeHtml(navaid.name)}</strong><br />Type: <strong>${escapeHtml(navaid.type)}</strong><br />Freq: ${navaid.frequencyMHz.toFixed(2)} MHz<br />${navaid.associatedAirport ? `Airport: ${escapeHtml(navaid.associatedAirport)}<br />` : ''}${navaid.elevationFeet ? `Elevation: ${navaid.elevationFeet.toLocaleString()} ft<br />` : ''}${navaid.distanceMilesFromCenter.toFixed(1)} mi @ ${navaid.bearingDegreesFromCenter.toFixed(0)}\u00b0 from center<br />${navaid.usageNotes ? `<em>${escapeHtml(navaid.usageNotes)}</em>` : ''}`
        const icon = getNavaidIcon(navaid, isSelected)
        const existing = markersRef.current.get(id)

        if (existing) {
          existing.setLatLng([navaid.latitude, navaid.longitude])
          existing.setPopupContent(popupHtml)
          existing.setIcon(icon)
          existing.setZIndexOffset(isSelected ? 500 : 100)
        } else {
          const marker = L.marker([navaid.latitude, navaid.longitude], { icon, zIndexOffset: isSelected ? 500 : 100 })
            .bindPopup(popupHtml)
            .on('click', () => onSelectAircraft(id))
            .addTo(map)
          markersRef.current.set(id, marker)
        }
      }
    }

    for (const [aircraftIdentifier, marker] of markersRef.current) {
      if (!seenIds.has(aircraftIdentifier)) {
        marker.remove()
        markersRef.current.delete(aircraftIdentifier)
      }
    }

    redrawTrail()
    redrawPlaybackMarker()

    if (followSelectedAircraft && selectedAircraftId) {
      const selectedMarker = markersRef.current.get(selectedAircraftId)

      if (selectedMarker) {
        map.panTo(selectedMarker.getLatLng())
      }
    }
  }, [tracks, sondes, navaids, selectedAircraftId, onSelectAircraft, redrawTrail, redrawPlaybackMarker, followSelectedAircraft, showNavaids, showClustering])

  useEffect(() => {
    const map = mapRef.current
    const marker = selectedAircraftId ? markersRef.current.get(selectedAircraftId) : undefined

    if (!map || !marker) {
      return
    }

    marker.openPopup()
    map.panTo(marker.getLatLng())
  }, [selectedAircraftId])

  useEffect(() => {
    redrawPlaybackMarker()
  }, [redrawPlaybackMarker])

  useEffect(() => {
    if (!selectedAircraftId || historyRef.current.has(selectedAircraftId)) {
      return
    }

    let cancelled = false

    async function loadHistory() {
      try {
        const response = await fetch(`/api/aircraft/${encodeURIComponent(selectedAircraftId ?? '')}/history?limit=300`)

        if (!response.ok || cancelled) {
          return
        }

        const samples = (await response.json()) as Array<{ latitude: number; longitude: number; recordedAtUtc: string }>

        if (cancelled || samples.length < 2) {
          return
        }

        historyRef.current.set(
          selectedAircraftId!,
          samples.map((sample) => ({ point: L.latLng(sample.latitude, sample.longitude), atUtc: new Date(sample.recordedAtUtc).getTime() })),
        )
        redrawTrail()
        redrawPlaybackMarker()
      } catch {
        // Cached history is a convenience seed; the trail will keep accumulating client-side regardless.
      }
    }

    void loadHistory()

    return () => {
      cancelled = true
    }
  }, [selectedAircraftId, redrawTrail, redrawPlaybackMarker])

  const selectedHistory = selectedAircraftId ? historyRef.current.get(selectedAircraftId) : undefined
  const canPlayback = Boolean(selectedAircraftId && selectedHistory && selectedHistory.length >= 2)

  return (
    <div className="aircraft-map-wrapper">
      <div className="aircraft-map" ref={containerRef} role="img" aria-label="Live aircraft map centered on Allen, Texas" />
      {canPlayback ? (
        <div className="playback-control" aria-label="Flight history playback">
          <label>
            Playback: {playbackMinutesAgo === 0 ? 'Live' : `${playbackMinutesAgo} min ago`}
            <input
              type="range"
              min={0}
              max={60}
              value={playbackMinutesAgo}
              onChange={(event) => setPlaybackMinutesAgo(Number(event.target.value))}
            />
          </label>
        </div>
      ) : null}
    </div>
  )
}
