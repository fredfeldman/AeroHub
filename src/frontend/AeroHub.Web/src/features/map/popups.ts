import { copyToClipboard } from '../../lib/clipboard.ts'
import { formatAge, formatTime } from '../../lib/format.ts'
import { bearingDegreesFromCenter, distanceMilesFromCenter } from '../../lib/geo.ts'
import type { AircraftTrack, Navaid, SondeTrack } from '../../types.ts'
import { classifyAircraft } from '../aircraft/classify.ts'
import { describeEmitterCategory } from '../aircraft/emitterCategories.ts'

// Popups are built as DOM nodes with text content, never HTML strings, so identifiers and
// names from feeds cannot inject markup, and nothing needs escaping. They are built only
// when a popup opens (or is open and its data changes), not on every track update.

type Child = Node | string

function el<K extends keyof HTMLElementTagNameMap>(tag: K, className?: string, ...children: Child[]): HTMLElementTagNameMap[K] {
  const element = document.createElement(tag)

  if (className) {
    element.className = className
  }

  element.append(...children)
  return element
}

/** One popup: each entry is a line, separated by line breaks as the old HTML popups were. */
function popup(lines: Child[][]): HTMLElement {
  const container = el('div', 'map-popup')

  lines.forEach((line, index) => {
    if (index > 0) {
      container.append(el('br'))
    }

    container.append(...line)
  })

  return container
}

function distanceLine(latitude: number, longitude: number) {
  return `${distanceMilesFromCenter(latitude, longitude).toFixed(0)} mi @ ${bearingDegreesFromCenter(latitude, longitude).toFixed(0)}° from center`
}

function ageLine(updatedAtUtc: string) {
  return `${formatAge(updatedAtUtc)} (updated ${formatTime(updatedAtUtc)})`
}

export function aircraftPopup(track: AircraftTrack): HTMLElement {
  const copyButton = el('button', undefined, 'Copy hex')
  copyButton.type = 'button'
  copyButton.addEventListener('click', () => void copyToClipboard(track.aircraftIdentifier))

  return popup([
    [el('strong', undefined, track.callsign ?? track.aircraftIdentifier), ' ', el('span', 'source-badge', track.sourceId)],
    [`${track.registration ?? 'Unregistered'} / ${track.aircraftType ?? describeEmitterCategory(track.emitterCategory)}`],
    [`${track.aircraftIdentifier} / ${track.confidence} / ${classifyAircraft(track)}${track.squawk ? ` / squawk ${track.squawk}` : ''}`],
    ['Source: ', el('em', undefined, track.provenance?.sourceName ?? track.sourceType ?? track.sourceId)],
    [`${track.altitudeFeet?.toLocaleString() ?? 'n/a'} ft / ${track.groundSpeedKnots?.toFixed(0) ?? 'n/a'} kt / ${track.trackDegrees?.toFixed(0) ?? 'n/a'}°`],
    [distanceLine(track.latitude!, track.longitude!)],
    [ageLine(track.updatedAtUtc)],
    [copyButton],
  ])
}

export function clusterPopup(tracks: AircraftTrack[]): HTMLElement {
  const names = tracks.map((item) => item.callsign ?? item.aircraftIdentifier).slice(0, 5).join(', ')
  return popup([[el('strong', undefined, `Group of ${tracks.length} aircraft`)], [`${names}${tracks.length > 5 ? '…' : ''}`]])
}

export function sondePopup(sonde: SondeTrack): HTMLElement {
  const altFt = sonde.altitudeMeters ? Math.round(sonde.altitudeMeters * 3.28084) : undefined
  const ascent = sonde.ascentRateMetersPerSecond != null
    ? `${sonde.ascentRateMetersPerSecond > 0 ? '+' : ''}${sonde.ascentRateMetersPerSecond.toFixed(1)} m/s`
    : 'n/a'

  return popup([
    [el('strong', undefined, `\u{1F388} RadioSonde ${sonde.serial}`)],
    [`Type: ${sonde.sondeType ?? 'Unknown'}`],
    [`Alt: ${sonde.altitudeMeters?.toLocaleString() ?? 'n/a'} m (${altFt?.toLocaleString() ?? 'n/a'} ft)`],
    [`Ascent: ${ascent}`],
    [`PTU: ${sonde.temperatureCelsius?.toFixed(1) ?? 'n/a'} °C / ${sonde.humidityPercent?.toFixed(1) ?? 'n/a'} % RH / ${sonde.pressureHpa?.toFixed(1) ?? 'n/a'} hPa`],
    [`Freq: ${sonde.frequencyMHz?.toFixed(3) ?? 'n/a'} MHz | Frame ${sonde.frameSequence ?? 'n/a'}`],
    [distanceLine(sonde.latitude!, sonde.longitude!)],
    [ageLine(sonde.updatedAtUtc)],
  ])
}

export function navaidPopup(navaid: Navaid): HTMLElement {
  const lines: Child[][] = [
    [el('strong', undefined, `\u{1F4E1} ${navaid.identifier} — ${navaid.name}`)],
    ['Type: ', el('strong', undefined, navaid.type)],
    [`Freq: ${navaid.frequencyMHz.toFixed(2)} MHz`],
  ]

  if (navaid.associatedAirport) {
    lines.push([`Airport: ${navaid.associatedAirport}`])
  }

  if (navaid.elevationFeet) {
    lines.push([`Elevation: ${navaid.elevationFeet.toLocaleString()} ft`])
  }

  lines.push([`${navaid.distanceMilesFromCenter.toFixed(1)} mi @ ${navaid.bearingDegreesFromCenter.toFixed(0)}° from center`])

  if (navaid.usageNotes) {
    lines.push([el('em', undefined, navaid.usageNotes)])
  }

  return popup(lines)
}
