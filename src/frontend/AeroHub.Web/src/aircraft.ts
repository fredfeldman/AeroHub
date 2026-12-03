// Center of Maidenhead grid locator EM13pc (near Allen, TX)
export const ALLEN_TX_CENTER: [number, number] = [33.104167, -96.708333]

export type AircraftTrack = {
  aircraftIdentifier: string
  updatedAtUtc: string
  latitude?: number
  longitude?: number
  altitudeFeet?: number
  sourceId: string
  confidence: string
  callsign?: string
  groundSpeedKnots?: number
  trackDegrees?: number
  sourceType: string
  correlationGroupId: string
  isStale: boolean
  emitterCategory?: string
  aircraftType?: string
  registration?: string
  operatorName?: string
  isMilitary?: boolean
  remoteIdSerialNumber?: string
  remoteIdOperatorId?: string
  remoteIdOperationType?: string
  remoteIdOperationTypeSource?: string
  remoteIdUasIdType?: string
  remoteIdUaType?: string
  remoteIdOperatorIdType?: number
  remoteIdMessageType?: string
  remoteIdAltitudeGeodeticMeters?: number
  remoteIdHeightAboveGroundMeters?: number
  remoteIdAltitudeBarometricMeters?: number
  remoteIdAltitudeReference?: string
  remoteIdVerticalSpeedMetersPerSecond?: number
  remoteIdHorizontalAccuracyMeters?: number
  remoteIdVerticalAccuracyMeters?: number
  remoteIdSpeedAccuracyMetersPerSecond?: number
  remoteIdDirectionAccuracyDegrees?: number
  remoteIdBroadcastAtUtc?: string
  remoteIdRadio?: string
  remoteIdSourceMac?: string
  remoteIdChannel?: number
  remoteIdRssi?: number
  remoteIdReceiverId?: string
  provenance: {
    path: string
    sourceId: string
    sourceName: string
    sourceApp?: string
    sourceFormat?: string
    rawReference: string
  }
}

export type AircraftClass = 'Military' | 'Government' | 'Commercial' | 'Civilian' | 'Unknown'

export const AIRCRAFT_CLASS_COLORS: Record<AircraftClass, string> = {
  Military: '#e06c75',
  Government: '#8a63d2',
  Commercial: '#4fc3d9',
  Civilian: '#9be7c0',
  Unknown: '#5f747c',
}

const MILITARY_OPERATOR_PATTERN = /AIR FORCE|NAVY|ARMY|MARINE CORPS|\bUSAF\b|\bUSN\b|\bUSMC\b|NATIONAL GUARD|\bDEFEN[CS]E\b|MILITARY/
const GOVERNMENT_OPERATOR_PATTERN = /UNITED STATES|\bU\.?S\.?\b|FEDERAL|CUSTOMS|BORDER PROTECTION|DEPARTMENT OF|\bFAA\b|\bNASA\b|SHERIFF|POLICE|STATE OF|COUNTY OF|CITY OF|GOVERNMENT|COAST GUARD/
const COMMERCIAL_CALLSIGN_PATTERN = /^[A-Z]{3}\d/

export function classifyAircraft(track: AircraftTrack): AircraftClass {
  if (track.remoteIdOperationType?.toUpperCase() === 'COMMERCIAL') {
    return 'Commercial'
  }

  const operator = track.operatorName?.toUpperCase().trim() ?? ''

  if (track.isMilitary || MILITARY_OPERATOR_PATTERN.test(operator)) {
    return 'Military'
  }

  if (GOVERNMENT_OPERATOR_PATTERN.test(operator)) {
    return 'Government'
  }

  const callsign = track.callsign?.toUpperCase().trim()
  const registration = track.registration?.toUpperCase().trim()

  if (callsign && callsign !== registration && COMMERCIAL_CALLSIGN_PATTERN.test(callsign)) {
    return 'Commercial'
  }

  if (operator || registration) {
    return 'Civilian'
  }

  return 'Unknown'
}

export function getAltitudeBandColor(altitudeFeet?: number): string {
  if (altitudeFeet === undefined) {
    return '#5f747c'
  }

  if (altitudeFeet < 1000) {
    return '#8fa2aa'
  }

  if (altitudeFeet < 10000) {
    return '#9be7c0'
  }

  if (altitudeFeet < 25000) {
    return '#e5c07b'
  }

  return '#e06c75'
}

const EARTH_RADIUS_MILES = 3958.8

export function distanceMilesFromCenter(latitude: number, longitude: number): number {
  const [centerLat, centerLon] = ALLEN_TX_CENTER
  const toRadians = (value: number) => (value * Math.PI) / 180
  const deltaLat = toRadians(latitude - centerLat)
  const deltaLon = toRadians(longitude - centerLon)
  const a =
    Math.sin(deltaLat / 2) ** 2 +
    Math.cos(toRadians(centerLat)) * Math.cos(toRadians(latitude)) * Math.sin(deltaLon / 2) ** 2
  return EARTH_RADIUS_MILES * 2 * Math.atan2(Math.sqrt(a), Math.sqrt(1 - a))
}

export function bearingDegreesFromCenter(latitude: number, longitude: number): number {
  const [centerLat, centerLon] = ALLEN_TX_CENTER
  const toRadians = (value: number) => (value * Math.PI) / 180
  const y = Math.sin(toRadians(longitude - centerLon)) * Math.cos(toRadians(latitude))
  const x =
    Math.cos(toRadians(centerLat)) * Math.sin(toRadians(latitude)) -
    Math.sin(toRadians(centerLat)) * Math.cos(toRadians(latitude)) * Math.cos(toRadians(longitude - centerLon))
  return (((Math.atan2(y, x) * 180) / Math.PI) + 360) % 360
}

export function sortAircraftTracks(tracks: AircraftTrack[]) {
  return [...tracks].sort((left, right) => (left.callsign ?? left.aircraftIdentifier).localeCompare(right.callsign ?? right.aircraftIdentifier))
}

export function formatHz(value: number) {
  if (value >= 1000000) {
    return `${(value / 1000000).toFixed(2)} MHz`
  }

  if (value >= 1000) {
    return `${(value / 1000).toFixed(0)} kHz`
  }

  return `${value.toFixed(0)} Hz`
}

export function formatCoordinate(latitude?: number | null, longitude?: number | null) {
  if (latitude == null || longitude == null) {
    return 'n/a'
  }

  return `${latitude.toFixed(3)}, ${longitude.toFixed(3)}`
}

export function formatBytes(value: number) {
  if (value >= 1024 * 1024 * 1024) {
    return `${(value / (1024 * 1024 * 1024)).toFixed(2)} GB`
  }

  if (value >= 1024 * 1024) {
    return `${(value / (1024 * 1024)).toFixed(2)} MB`
  }

  if (value >= 1024) {
    return `${(value / 1024).toFixed(1)} KB`
  }

  return `${value.toFixed(0)} B`
}


// Spreadsheet apps evaluate cells that start with these characters as formulas, so a
// hostile callsign like "=HYPERLINK(...)" could run when an exported CSV is opened.
const FORMULA_TRIGGER_PATTERN = /^[=+\-@\t\r]/

export function toCsvCell(value: string | number | boolean | null | undefined): string {
  if (value == null) {
    return '""'
  }

  if (typeof value === 'number' || typeof value === 'boolean') {
    return `"${String(value)}"`
  }

  const text = FORMULA_TRIGGER_PATTERN.test(value) ? `'${value}` : value
  return `"${text.replace(/"/g, '""')}"`
}

export function toCsv(rows: ReadonlyArray<ReadonlyArray<string | number | boolean | null | undefined>>): string {
  return rows.map((row) => row.map(toCsvCell).join(',')).join('\r\n')
}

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
