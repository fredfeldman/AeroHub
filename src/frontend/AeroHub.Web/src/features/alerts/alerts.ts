import type { AircraftAlert, AircraftTrack } from '../../types.ts'

const EMERGENCY_SQUAWKS = new Set(['7500', '7600', '7700'])

/** The readsb/dump1090-fa emergency statuses the backend alerts on (AircraftAlertRules). */
const EMERGENCY_STATUSES = new Set(['general', 'lifeguard', 'minfuel', 'nordo', 'unlawful', 'downed', 'reserved'])

/** Cleared alerts kept for the "recently cleared" list. */
const CLEARED_HISTORY = 20

/** The same rule as the backend: an emergency squawk, or one of the ADS-B emergency statuses. */
export function isEmergencyTrack(track: Pick<AircraftTrack, 'squawk' | 'emergency'>): boolean {
  return (track.squawk !== undefined && EMERGENCY_SQUAWKS.has(track.squawk)) || (track.emergency !== undefined && EMERGENCY_STATUSES.has(track.emergency))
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

/**
 * Adds or replaces one alert (a raise, or the clear of an earlier raise). A clear is final: a
 * raise for the same id that arrives after it is late, not a new emergency.
 */
export function applyAlert(current: AircraftAlert[], alert: AircraftAlert): AircraftAlert[] {
  if (alert.isActive && current.some((item) => item.id === alert.id && !item.isActive)) {
    return current
  }

  return sortAlerts([...current.filter((item) => item.id !== alert.id), alert])
}

/**
 * Active alerts in a fresh snapshot that the console didn't know about (raised while it was
 * disconnected). A backend restart re-raises ongoing emergencies under new ids, so an active
 * alert for the same aircraft and kind also counts as known.
 */
export function newlyActiveAlerts(known: AircraftAlert[], snapshot: AircraftAlert[]): AircraftAlert[] {
  const knownIds = new Set(known.map((alert) => alert.id))
  const knownEmergencies = new Set(known.filter((alert) => alert.isActive).map((alert) => `${alert.aircraftIdentifier}|${alert.kind}`))
  return snapshot.filter(
    (alert) => alert.isActive && !knownIds.has(alert.id) && !knownEmergencies.has(`${alert.aircraftIdentifier}|${alert.kind}`),
  )
}

/** "AAL123 (N12345)", falling back to the ICAO address. */
export function describeAlertAircraft(alert: AircraftAlert): string {
  const name = alert.callsign ?? alert.aircraftIdentifier
  return alert.registration ? `${name} (${alert.registration})` : name
}
