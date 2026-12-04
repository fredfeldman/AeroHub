import { describe, expect, it } from 'vitest'
import { CRITICAL_ALERT_PATTERN, shouldPlayAlertSound } from './sound.ts'

describe('shouldPlayAlertSound', () => {
  it('sounds only critical alerts, and only when turned on', () => {
    expect(shouldPlayAlertSound(true, { severity: 'Critical' })).toBe(true)
    expect(shouldPlayAlertSound(true, { severity: 'Warning' })).toBe(false)
    expect(shouldPlayAlertSound(false, { severity: 'Critical' })).toBe(false)
  })
})

describe('CRITICAL_ALERT_PATTERN', () => {
  it('is three high-low pairs of non-overlapping beeps, about two seconds long', () => {
    expect(CRITICAL_ALERT_PATTERN.map((beep) => beep.frequencyHz)).toEqual([960, 720, 960, 720, 960, 720])

    for (let index = 1; index < CRITICAL_ALERT_PATTERN.length; index++) {
      const previous = CRITICAL_ALERT_PATTERN[index - 1]
      expect(CRITICAL_ALERT_PATTERN[index].startSeconds).toBeGreaterThan(previous.startSeconds + previous.durationSeconds)
    }

    const last = CRITICAL_ALERT_PATTERN.at(-1)!
    expect(last.startSeconds + last.durationSeconds).toBeCloseTo(1.88, 2)
  })
})
