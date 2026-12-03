import type { AircraftClass, AircraftTrack } from '../../types.ts'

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

export const ALL_AIRCRAFT_CLASSES: AircraftClass[] = ['Military', 'Government', 'Commercial', 'Civilian', 'Unknown']
