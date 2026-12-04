import type { AircraftAlert, AircraftTrack } from '../../types.ts'

const EMERGENCY_SQUAWKS = new Set(['7500', '7600', '7700'])

/** Cleared alerts kept for the "recently cleared" list. */
const CLEARED_HISTORY = 20

/** The same rule as the backend: an emergency squawk, or any ADS-B emergency status but "none". */
export function isEmergencyTrack(track: Pick<AircraftTrack, 'squawk' | 'emergency'>): boolean {
  return (track.squawk !== undefined && EMERGENCY_SQUAWKS.has(track.squawk)) || (track.emergency !== undefined && track.emergency !== 'none')
}

/** Active alerts first (newest first), then cleared ones (most recently cleared first). */
export function sortAlerts(alerts: AircraftAlert[]): AircraftAlert[] {
  const active = alerts.filter((alert) => alert.isActive).sort((a, b) => b.raisedAtUtc.localeCompare(a.raisedAtUtc))
  const cleared = alerts
    .filter((alert) => !alert.isActive)
    .sort((a, b) => (b.clearedAtUtc ?? '').localeCompare(a.clearedAtUtc ?? ''))
    .slice(0, CLEARED_HISTORY)

  return [...active, ...cleared]
}

/** Adds or replaces one alert (a raise, or the clear of an earlier raise). */
export function applyAlert(current: AircraftAlert[], alert: AircraftAlert): AircraftAlert[] {
  return sortAlerts([...current.filter((item) => item.id !== alert.id), alert])
}

/** "AAL123 (N12345)", falling back to the ICAO address. */
export function describeAlertAircraft(alert: AircraftAlert): string {
  const name = alert.callsign ?? alert.aircraftIdentifier
  return alert.registration ? `${name} (${alert.registration})` : name
}
