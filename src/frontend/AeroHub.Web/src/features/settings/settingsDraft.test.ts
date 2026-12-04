import { describe, expect, it } from 'vitest'
import type { DecoderSettings } from '../../types.ts'
import { applyFormFields } from './settingsDraft.ts'

function settings(overrides: Partial<DecoderSettings> = {}): DecoderSettings {
  return {
    wefax: { isInverted: false, slantCorrection: 0, ioc: 576, lineRateRpm: 120 },
    dump1090: { host: 'old-host', port: 8080, jsonPath: '/data/aircraft.json', pollIntervalSeconds: 5, autoConnect: false },
    feeders: [],
    hardwareSources: [],
    frequencyProfiles: [],
    staleTrackTimeoutMinutes: 15,
    minimumConfidenceFilter: 'Unknown',
    ...overrides,
  }
}

describe('applyFormFields', () => {
  it('keeps the form edits and takes every other section from the latest settings', () => {
    const draft = settings({ staleTrackTimeoutMinutes: 45, wefax: { isInverted: false, slantCorrection: 0, ioc: 288, lineRateRpm: 90 } })
    const feeders = [{ feederId: 'sbs-server', host: '127.0.0.1', port: 30003, stationId: '', autoStart: true }]
    const latest = settings({
      feeders,
      wefax: { isInverted: true, slantCorrection: 1.5, ioc: 576, lineRateRpm: 120 },
      dump1090: { host: 'old-host', port: 30080, jsonPath: '/tar1090/data/aircraft.json', pollIntervalSeconds: 2, autoConnect: false },
    })

    const saved = applyFormFields(latest, draft)

    expect(saved.staleTrackTimeoutMinutes).toBe(45)
    expect(saved.wefax).toEqual({ isInverted: true, slantCorrection: 1.5, ioc: 288, lineRateRpm: 90 })
    expect(saved.feeders).toBe(feeders)
    expect(saved.dump1090).toEqual({ host: 'old-host', port: 30080, jsonPath: '/tar1090/data/aircraft.json', pollIntervalSeconds: 2, autoConnect: false })
  })
})
