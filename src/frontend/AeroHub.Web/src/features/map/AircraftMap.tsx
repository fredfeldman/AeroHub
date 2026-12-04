import L from 'leaflet'
import { useCallback, useEffect, useRef, useState } from 'react'
import { ALLEN_TX_CENTER, MILES_TO_METERS } from '../../lib/geo.ts'
import type { AircraftTrack, Navaid, SondeTrack } from '../../types.ts'
import { isEmergencyTrack } from '../alerts/alerts.ts'
import { getAircraftIcon, getClusterIcon, getNavaidIcon, getSondeIcon, type IconSpec } from './icons.ts'
import { aircraftPopup, clusterPopup, navaidPopup, sondePopup } from './popups.ts'
import { expiredHistoryIds, mergeHistoryEntries } from './historyMerge.ts'
import { MAX_TRACK_HISTORY_POINTS, recordTrackHistory, type TrackHistoryEntry } from './trackHistory.ts'

const RANGE_RING_MILES = [50, 100, 150, 200]

const MAP_VIEW_STORAGE_KEY = 'aerohub-map-view'

/** Trails are kept this long after an aircraft leaves the map: the 60-minute playback window and a margin. */
const HISTORY_KEEP_MS = 65 * 60_000

type MarkerSpec = {
  latLng: L.LatLngExpression
  icon: IconSpec
  opacity: number
  zIndexOffset: number
  /** What the popup shows: the popup is rebuilt only when this changes (an object compares by identity). */
  popupSource: unknown
  popup(): HTMLElement
  onClick(): void
}

/** A marker plus what it was last drawn from, so an update touches only what changed. */
type MarkerEntry = {
  marker: L.Marker
  iconKey: string
  opacity: number
  zIndexOffset: number
  popupSource: unknown
  popup(): HTMLElement
  onClick(): void
}

/** Creates or updates one marker. Popups are built only when opened, or when open and stale. */
function syncMarker(map: L.Map, markers: Map<string, MarkerEntry>, id: string, spec: MarkerSpec) {
  const entry = markers.get(id)

  if (!entry) {
    const created: MarkerEntry = { ...spec, iconKey: spec.icon.key, marker: L.marker(spec.latLng, { icon: spec.icon.build(), opacity: spec.opacity, zIndexOffset: spec.zIndexOffset }) }
    // Both read through the entry, so they always use the latest data and handler.
    created.marker.bindPopup(() => created.popup()).on('click', () => created.onClick()).addTo(map)
    markers.set(id, created)
    return
  }

  const latLng = L.latLng(spec.latLng)

  if (!entry.marker.getLatLng().equals(latLng)) {
    entry.marker.setLatLng(latLng)
  }

  if (entry.iconKey !== spec.icon.key) {
    entry.marker.setIcon(spec.icon.build())
    entry.iconKey = spec.icon.key
  }

  if (entry.opacity !== spec.opacity) {
    entry.marker.setOpacity(spec.opacity)
    entry.opacity = spec.opacity
  }

  if (entry.zIndexOffset !== spec.zIndexOffset) {
    entry.marker.setZIndexOffset(spec.zIndexOffset)
    entry.zIndexOffset = spec.zIndexOffset
  }

  entry.popup = spec.popup
  entry.onClick = spec.onClick
  const popupChanged = entry.popupSource !== spec.popupSource
  entry.popupSource = spec.popupSource

  // Only when what it shows changed: an update on every batch moved focus out of the popup
  // and, through auto-pan, pulled the map back while it was being dragged.
  const popup = entry.marker.getPopup()

  if (popupChanged && popup && entry.marker.isPopupOpen()) {
    const autoPan = popup.options.autoPan
    popup.options.autoPan = false
    popup.update()
    popup.options.autoPan = autoPan
  }
}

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
  focusRequest = 0,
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
  /** Bumped to pan to the selected aircraft again, even when the selection hasn't changed. */
  focusRequest?: number
}) {
  const containerRef = useRef<HTMLDivElement | null>(null)
  const mapRef = useRef<L.Map | null>(null)
  const markersRef = useRef<Map<string, MarkerEntry>>(new Map())
  const historyRef = useRef<Map<string, TrackHistoryEntry[]>>(new Map())
  // Aircraft whose saved history has been asked for (the map records points for every
  // aircraft it shows, so "has history" can't tell whether the server's was loaded).
  const historyRequestedRef = useRef<Set<string>>(new Set())
  // Clusters depend on the zoom level, so a zoom must redraw the markers.
  const [mapZoom, setMapZoom] = useState<number | null>(null)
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

    map.on('zoomend', () => setMapZoom(map.getZoom()))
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

      recordTrackHistory(historyRef.current, track.aircraftIdentifier, track.latitude!, track.longitude!, new Date(track.updatedAtUtc).getTime())
      syncMarker(map, markersRef.current, track.aircraftIdentifier, {
        latLng: [track.latitude!, track.longitude!],
        icon: getAircraftIcon(track, isSelected),
        opacity: track.isStale ? 0.45 : 1,
        zIndexOffset: isSelected ? 1000 : isEmergencyTrack(track) ? 900 : 0,
        popupSource: track,
        popup: () => aircraftPopup(track),
        onClick: () => onSelectAircraft(track.aircraftIdentifier),
      })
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
        // An aircraft in an emergency is never hidden inside a group marker, nor is the
        // selected one: picking it from the list must pan to it, open its popup and follow it.
        if (isEmergencyTrack(track) || track.aircraftIdentifier === selectedAircraftId) {
          renderAircraftMarker(track)
          continue
        }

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

          for (const track of cluster.tracks) {
            recordTrackHistory(historyRef.current, track.aircraftIdentifier, track.latitude!, track.longitude!, new Date(track.updatedAtUtc).getTime())
          }

          syncMarker(map, markersRef.current, clusterId, {
            latLng: [cluster.centerLat, cluster.centerLon],
            icon: getClusterIcon(cluster.tracks.length, containsSelected),
            opacity: 1,
            zIndexOffset: containsSelected ? 1000 : 100,
            popupSource: cluster.tracks.map((item) => `${item.aircraftIdentifier}@${item.updatedAtUtc}`).join(','),
            popup: () => clusterPopup(cluster.tracks),
            onClick: () => map.setView([cluster.centerLat, cluster.centerLon], zoom + 2),
          })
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

      recordTrackHistory(historyRef.current, id, sonde.latitude, sonde.longitude, new Date(sonde.updatedAtUtc).getTime())
      syncMarker(map, markersRef.current, id, {
        latLng: [sonde.latitude, sonde.longitude],
        icon: getSondeIcon(sonde, isSelected),
        opacity: sonde.isStale ? 0.45 : 1,
        zIndexOffset: isSelected ? 1000 : 0,
        popupSource: sonde,
        popup: () => sondePopup(sonde),
        onClick: () => onSelectAircraft(id),
      })
    }

    if (showNavaids) {
      for (const navaid of navaids) {
        const id = `navaid-${navaid.identifier}`
        seenIds.add(id)
        const isSelected = id === selectedAircraftId

        syncMarker(map, markersRef.current, id, {
          latLng: [navaid.latitude, navaid.longitude],
          icon: getNavaidIcon(navaid, isSelected),
          opacity: 1,
          zIndexOffset: isSelected ? 500 : 100,
          popupSource: navaid,
          popup: () => navaidPopup(navaid),
          onClick: () => onSelectAircraft(id),
        })
      }
    }

    for (const [markerId, entry] of markersRef.current) {
      if (!seenIds.has(markerId)) {
        entry.marker.remove()
        markersRef.current.delete(markerId)
      }
    }

    // Forget trails of aircraft that left more than the playback window ago.
    for (const id of expiredHistoryIds(historyRef.current, seenIds, Date.now() - HISTORY_KEEP_MS)) {
      if (id !== selectedAircraftId) {
        historyRef.current.delete(id)
        historyRequestedRef.current.delete(id)
      }
    }

    redrawTrail()
    redrawPlaybackMarker()

    if (followSelectedAircraft && selectedAircraftId) {
      const selectedMarker = markersRef.current.get(selectedAircraftId)?.marker

      if (selectedMarker) {
        map.panTo(selectedMarker.getLatLng())
      }
    }
  }, [tracks, sondes, navaids, selectedAircraftId, onSelectAircraft, redrawTrail, redrawPlaybackMarker, followSelectedAircraft, showNavaids, showClustering, mapZoom])

  useEffect(() => {
    const map = mapRef.current
    const marker = selectedAircraftId ? markersRef.current.get(selectedAircraftId)?.marker : undefined

    if (!map || !marker) {
      return
    }

    marker.openPopup()
    map.panTo(marker.getLatLng())
  }, [selectedAircraftId, focusRequest])

  useEffect(() => {
    redrawPlaybackMarker()
  }, [redrawPlaybackMarker])

  // Read by the history fetch when it finishes: by then the selection, track toggle or playback
  // slider may have changed, and the fetch must not be cancelled (and lost) because of that.
  const latestRef = useRef({ selectedAircraftId, redrawTrail, redrawPlaybackMarker })
  useEffect(() => {
    latestRef.current = { selectedAircraftId, redrawTrail, redrawPlaybackMarker }
  })

  useEffect(() => {
    const id = selectedAircraftId

    if (!id || id.startsWith('sonde-') || id.startsWith('navaid-') || historyRequestedRef.current.has(id)) {
      return
    }

    historyRequestedRef.current.add(id)

    async function loadHistory(aircraftId: string) {
      try {
        const response = await fetch(`/api/aircraft/${encodeURIComponent(aircraftId)}/history?limit=300`)

        if (!response.ok) {
          historyRequestedRef.current.delete(aircraftId)
          return
        }

        const samples = (await response.json()) as Array<{ latitude: number; longitude: number; recordedAtUtc: string }>

        if (samples.length === 0) {
          return
        }

        // Saved positions first, then the points gathered since the page loaded. Merged even if
        // another aircraft is selected now: the history is kept per aircraft.
        historyRef.current.set(
          aircraftId,
          mergeHistoryEntries(
            historyRef.current.get(aircraftId) ?? [],
            samples.map((sample) => ({ point: L.latLng(sample.latitude, sample.longitude), atUtc: new Date(sample.recordedAtUtc).getTime() })),
            MAX_TRACK_HISTORY_POINTS,
          ),
        )

        if (latestRef.current.selectedAircraftId === aircraftId) {
          latestRef.current.redrawTrail()
          latestRef.current.redrawPlaybackMarker()
        }
      } catch {
        // Cached history is a convenience seed; the trail will keep accumulating client-side regardless.
        historyRequestedRef.current.delete(aircraftId)
      }
    }

    void loadHistory(id)
  }, [selectedAircraftId])

  const selectedHistory = selectedAircraftId ? historyRef.current.get(selectedAircraftId) : undefined
  const canPlayback = Boolean(selectedAircraftId && selectedHistory && selectedHistory.length >= 2)

  return (
    <div className="aircraft-map-wrapper">
      {/* A region, not an image: role="img" hid the zoom buttons and aircraft markers inside it from screen readers. */}
      <div className="aircraft-map" ref={containerRef} role="region" aria-label="Live aircraft map centered on Allen, Texas" />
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
