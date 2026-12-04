import { describe, expect, it } from 'vitest'
import type { AircraftAlert } from '../../types.ts'
import { applyAlert, describeAlertAircraft, isEmergencyTrack, sortAlerts } from './alerts.ts'

function alert(overrides: Partial<AircraftAlert>): AircraftAlert {
  return {
    id: 'alert-1',
    aircraftIdentifier: 'A1B2C3',
    kind: 'emergency',
    severity: 'Critical',
    description: 'Squawk 7700: general emergency',
    raisedAtUtc: '2026-12-04T12:00:00Z',
    lastSeenAtUtc: '2026-12-04T12:00:00Z',
    isActive: true,
    ...overrides,
  }
}

describe('isEmergencyTrack', () => {
  it('flags emergency squawks and the emergency statuses the backend alerts on', () => {
    expect(isEmergencyTrack({ squawk: '7700' })).toBe(true)
    expect(isEmergencyTrack({ squawk: '7500' })).toBe(true)
    expect(isEmergencyTrack({ squawk: '1200', emergency: 'minfuel' })).toBe(true)
    expect(isEmergencyTrack({ squawk: '1200', emergency: 'none' })).toBe(false)
    expect(isEmergencyTrack({ squawk: '1200', emergency: 'unknown' })).toBe(false)
    expect(isEmergencyTrack({})).toBe(false)
  })
})

describe('alert list', () => {
  it('replaces a raised alert with its cleared version and keeps active ones first', () => {
    const older = alert({ id: 'alert-1', raisedAtUtc: '2026-12-04T12:00:00Z' })
    const newer = alert({ id: 'alert-2', aircraftIdentifier: 'D4E5F6', raisedAtUtc: '2026-12-04T12:05:00Z' })
    let alerts = sortAlerts([older, newer])
    expect(alerts.map((item) => item.id)).toEqual(['alert-2', 'alert-1'])

    alerts = applyAlert(alerts, { ...newer, isActive: false, clearedAtUtc: '2026-12-04T12:10:00Z', clearedReason: 'reported-normal' })

    expect(alerts.map((item) => [item.id, item.isActive])).toEqual([
      ['alert-1', true],
      ['alert-2', false],
    ])
  })

  it('ignores a raise that arrives after the clear of the same alert', () => {
    const cleared = alert({ isActive: false, clearedAtUtc: '2026-12-04T12:10:00Z', clearedReason: 'reported-normal' })

    const alerts = applyAlert([cleared], alert({}))

    expect(alerts).toEqual([cleared])
  })

  it('names the aircraft by callsign and registration when known', () => {
    expect(describeAlertAircraft(alert({ callsign: 'AAL123', registration: 'N12345' }))).toBe('AAL123 (N12345)')
    expect(describeAlertAircraft(alert({}))).toBe('A1B2C3')
  })
})
