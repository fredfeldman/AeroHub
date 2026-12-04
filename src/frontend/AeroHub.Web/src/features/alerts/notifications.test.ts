import { describe, expect, it } from 'vitest'
import type { AircraftAlert } from '../../types.ts'
import { alertNotificationContent, shouldNotify } from './notifications.ts'

const alert: AircraftAlert = {
  id: 'alert-7',
  aircraftIdentifier: 'A1B2C3',
  kind: 'emergency',
  severity: 'Critical',
  description: 'Squawk 7700: general emergency',
  squawk: '7700',
  callsign: 'AAL123',
  registration: 'N12345',
  altitudeFeet: 12500,
  raisedAtUtc: '2026-12-04T12:00:00Z',
  lastSeenAtUtc: '2026-12-04T12:00:00Z',
  isActive: true,
}

describe('shouldNotify', () => {
  it('needs the operator to want it, the browser to allow it and the console to be out of view', () => {
    expect(shouldNotify({ wanted: true, support: 'granted', consoleInView: false })).toBe(true)
    expect(shouldNotify({ wanted: true, support: 'granted', consoleInView: true })).toBe(false)
    expect(shouldNotify({ wanted: false, support: 'granted', consoleInView: false })).toBe(false)
    expect(shouldNotify({ wanted: true, support: 'denied', consoleInView: false })).toBe(false)
    expect(shouldNotify({ wanted: true, support: 'default', consoleInView: false })).toBe(false)
    expect(shouldNotify({ wanted: true, support: 'unsupported', consoleInView: false })).toBe(false)
  })
})

describe('alertNotificationContent', () => {
  it('names the aircraft and keeps critical alerts on screen', () => {
    const { title, options } = alertNotificationContent(alert)

    expect(title).toBe('EMERGENCY: AAL123 (N12345)')
    expect(options.body).toBe('Squawk 7700: general emergency\nSquawk 7700 · 12,500 ft · A1B2C3')
    expect(options.tag).toBe('aerohub-alert-alert-7')
    expect(options.requireInteraction).toBe(true)
  })

  it('lets warnings fade and copes with missing details', () => {
    const { title, options } = alertNotificationContent({
      ...alert,
      severity: 'Warning',
      description: 'Squawk 7600: radio failure',
      squawk: undefined,
      altitudeFeet: undefined,
      callsign: undefined,
      registration: undefined,
    })

    expect(title).toBe('Alert: A1B2C3')
    expect(options.body).toBe('Squawk 7600: radio failure\nA1B2C3')
    expect(options.requireInteraction).toBe(false)
  })
})
