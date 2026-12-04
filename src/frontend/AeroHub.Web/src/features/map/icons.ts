import L from 'leaflet'
import planeIconUrl from '../../assets/aircraft-icons/plane.png'
import selectedPlaneIconUrl from '../../assets/aircraft-icons/splane.png'
import { escapeHtml } from '../../lib/escapeHtml.ts'
import type { AircraftTrack, Navaid, SondeTrack } from '../../types.ts'
import { getAltitudeBandColor } from '../aircraft/classify.ts'
import { isEmergencyTrack } from '../alerts/alerts.ts'
import { DEFAULT_CATEGORY_INFO, EMITTER_CATEGORY_INFO } from '../aircraft/emitterCategories.ts'

/**
 * A marker icon plus a key naming everything it is drawn from. Replacing a Leaflet icon
 * rebuilds the marker's DOM, so the map compares keys and only rebuilds when one changes.
 */
export type IconSpec = { key: string; build(): L.DivIcon }

export function getAircraftIcon(track: AircraftTrack, isSelected: boolean): IconSpec {
  const info = (track.emitterCategory && EMITTER_CATEGORY_INFO[track.emitterCategory]) || DEFAULT_CATEGORY_INFO
  const useSelectedArt = isSelected && info.iconUrl === planeIconUrl
  const iconUrl = useSelectedArt ? selectedPlaneIconUrl : info.iconUrl
  // Whole degrees: finer headings are invisible at icon size and would only churn the DOM.
  const rotation = info.rotatable ? Math.round(track.trackDegrees ?? 0) : 0
  const size = isSelected ? 34 : 24
  const bandColor = getAltitudeBandColor(track.altitudeFeet)
  const emergency = isEmergencyTrack(track)
  const className = ['aircraft-marker-icon', isSelected ? 'selected' : '', emergency ? 'emergency' : ''].filter(Boolean).join(' ')

  return { key: `aircraft|${iconUrl}|${rotation}|${size}|${bandColor}|${isSelected}|${emergency}`, build: () => L.divIcon({
    className,
    html: `<span class="altitude-band" style="background:${bandColor};"></span><img src="${iconUrl}" alt="" style="width:${size}px;height:${size}px;transform:rotate(${rotation}deg);" />`,
    iconSize: [size, size],
    iconAnchor: [size / 2, size / 2],
    popupAnchor: [0, -size / 2],
  }) }
}

export function getSondeIcon(sonde: SondeTrack, isSelected: boolean): IconSpec {
  const size = isSelected ? 32 : 24
  const color = sonde.burstKill ? '#e06c75' : '#e5c07b'
  const svg = `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" width="${size}" height="${size}" fill="${color}"><path d="M12 2C8.13 2 5 5.13 5 9c0 5.25 7 13 7 13s7-7.75 7-13c0-3.87-3.13-7-7-7zm0 9.5c-1.38 0-2.5-1.12-2.5-2.5s1.12-2.5 2.5-2.5 2.5 1.12 2.5 2.5-1.12 2.5-2.5 2.5z"/></svg>`

  return { key: `sonde|${sonde.serial}|${size}|${color}`, build: () => L.divIcon({
    className: isSelected ? 'sonde-marker-icon selected' : 'sonde-marker-icon',
    html: `<span class="sonde-symbol" title="RadioSonde ${escapeHtml(sonde.serial)}">${svg}</span>`,
    iconSize: [size, size],
    iconAnchor: [size / 2, size / 2],
    popupAnchor: [0, -size / 2],
  }) }
}

export function getNavaidIcon(navaid: Navaid, isSelected: boolean): IconSpec {
  const size = isSelected ? 24 : 18
  let svg = ''
  let color = '#4fc3d9'

  if (navaid.type === 'Vortac' || navaid.type === 'VorDme') {
    color = '#4fc3d9'
    svg = `<svg viewBox="0 0 24 24" width="${size}" height="${size}"><polygon points="12,2 20.66,7 20.66,17 12,22 3.34,17 3.34,7" fill="#111e24" stroke="${color}" stroke-width="2.5"/><rect x="8" y="8" width="8" height="8" fill="${color}"/></svg>`
  } else if (navaid.type === 'Vor' || navaid.type === 'Dvor') {
    color = '#9be7c0'
    svg = `<svg viewBox="0 0 24 24" width="${size}" height="${size}"><polygon points="12,2 20.66,7 20.66,17 12,22 3.34,17 3.34,7" fill="#111e24" stroke="${color}" stroke-width="2.5"/><circle cx="12" cy="12" r="3" fill="${color}"/></svg>`
  } else if (navaid.type === 'IlsLocalizer' || navaid.type === 'IlsGlideslope') {
    color = '#e5c07b'
    svg = `<svg viewBox="0 0 24 24" width="${size}" height="${size}"><polygon points="12,2 22,22 2,22" fill="#111e24" stroke="${color}" stroke-width="2.5"/><line x1="12" y1="2" x2="12" y2="22" stroke="${color}" stroke-width="2"/></svg>`
  } else if (navaid.type === 'Ndb') {
    color = '#e06c75'
    svg = `<svg viewBox="0 0 24 24" width="${size}" height="${size}"><circle cx="12" cy="12" r="9" fill="none" stroke="${color}" stroke-width="2" stroke-dasharray="3 2"/><circle cx="12" cy="12" r="4" fill="${color}"/></svg>`
  } else {
    color = '#8a63d2'
    svg = `<svg viewBox="0 0 24 24" width="${size}" height="${size}"><rect x="4" y="4" width="16" height="16" fill="#111e24" stroke="${color}" stroke-width="2.5"/><circle cx="12" cy="12" r="3" fill="${color}"/></svg>`
  }

  const width = size + 20
  const height = size + 14

  return { key: `navaid|${navaid.identifier}|${navaid.type}|${isSelected}`, build: () => L.divIcon({
    className: isSelected ? 'navaid-marker-icon selected' : 'navaid-marker-icon',
    html: `<div class="navaid-symbol-wrapper">${svg}<span class="navaid-label" style="border-color:${color};">${escapeHtml(navaid.identifier)}</span></div>`,
    iconSize: [width, height],
    iconAnchor: [width / 2, size / 2],
    popupAnchor: [0, -size / 2],
  }) }
}

export function getClusterIcon(count: number, containsSelected: boolean): IconSpec {
  const size = count > 20 ? 38 : count > 5 ? 32 : 26
  return { key: `cluster|${count}|${containsSelected}`, build: () => L.divIcon({
    className: containsSelected ? 'cluster-marker-icon selected' : 'cluster-marker-icon',
    html: `<span>${count}</span>`,
    iconSize: [size, size],
    iconAnchor: [size / 2, size / 2],
  }) }
}
