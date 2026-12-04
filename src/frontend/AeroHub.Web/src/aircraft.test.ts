import { describe, expect, it } from 'vitest'
import { classifyAircraft, getAltitudeBandColor } from './features/aircraft/classify.ts'
import { buildTracksCsv } from './features/aircraft/export.ts'
import { mergeAircraftTracks, sortAircraftTracks } from './features/aircraft/tracks.ts'
import { toCsvCell } from './lib/csv.ts'
import { formatBytes, formatCoordinate, formatHz } from './lib/format.ts'
import { ALLEN_TX_CENTER, bearingDegreesFromCenter, distanceMilesFromCenter } from './lib/geo.ts'
import type { AircraftTrack } from './types.ts'

function track(overrides: Partial<AircraftTrack> & { aircraftIdentifier: string }): AircraftTrack {
  return {
    provenance: { path: 'test', sourceId: 'test', sourceName: 'Test', rawReference: 'test' },
    updatedAtUtc: '2026-12-03T12:00:00Z',
    sourceId: 'test',
    confidence: 'High',
    sourceType: 'Adsb',
    correlationGroupId: overrides.aircraftIdentifier,
    isStale: false,
    ...overrides,
  }
}

describe('classifyAircraft', () => {
  it('flags military by flag or operator name', () => {
    expect(classifyAircraft(track({ aircraftIdentifier: 'AE0001', isMilitary: true }))).toBe('Military')
    expect(classifyAircraft(track({ aircraftIdentifier: 'AE0002', operatorName: 'United States Air Force' }))).toBe('Military')
  })

  it('recognises government operators', () => {
    expect(classifyAircraft(track({ aircraftIdentifier: 'A00001', operatorName: 'Collin County Sheriff' }))).toBe('Government')
  })

  it('treats airline-style callsigns as commercial', () => {
    expect(classifyAircraft(track({ aircraftIdentifier: 'A00002', callsign: 'AAL123', registration: 'N123AA' }))).toBe('Commercial')
  })

  it('does not treat a registration used as callsign as commercial', () => {
    expect(classifyAircraft(track({ aircraftIdentifier: 'A00003', callsign: 'N123AB', registration: 'N123AB' }))).toBe('Civilian')
  })

  it('honours Remote ID commercial operation type', () => {
    expect(classifyAircraft(track({ aircraftIdentifier: 'RID:1', remoteIdOperationType: 'commercial' }))).toBe('Commercial')
  })

  it('falls back to Unknown', () => {
    expect(classifyAircraft(track({ aircraftIdentifier: 'A00004' }))).toBe('Unknown')
  })
})

describe('getAltitudeBandColor', () => {
  it('maps altitude bands', () => {
    expect(getAltitudeBandColor(undefined)).toBe('#5f747c')
    expect(getAltitudeBandColor(500)).toBe('#8fa2aa')
    expect(getAltitudeBandColor(5000)).toBe('#9be7c0')
    expect(getAltitudeBandColor(20000)).toBe('#e5c07b')
    expect(getAltitudeBandColor(36000)).toBe('#e06c75')
  })
})

describe('distance and bearing from the receiver', () => {
  const [lat, lon] = ALLEN_TX_CENTER

  it('is zero at the center', () => {
    expect(distanceMilesFromCenter(lat, lon)).toBeCloseTo(0, 6)
  })

  it('measures one degree of latitude as ~69 miles due north', () => {
    expect(distanceMilesFromCenter(lat + 1, lon)).toBeCloseTo(69.1, 0)
    expect(bearingDegreesFromCenter(lat + 1, lon)).toBeCloseTo(0, 3)
  })

  it('reports east and west bearings in 0-360', () => {
    expect(bearingDegreesFromCenter(lat, lon + 1)).toBeCloseTo(90, 0)
    expect(bearingDegreesFromCenter(lat, lon - 1)).toBeCloseTo(270, 0)
  })
})

describe('formatters', () => {
  it('formats frequencies', () => {
    expect(formatHz(1090000000)).toBe('1090.00 MHz')
    expect(formatHz(12500)).toBe('13 kHz')
    expect(formatHz(440)).toBe('440 Hz')
  })

  it('formats byte counts', () => {
    expect(formatBytes(512)).toBe('512 B')
    expect(formatBytes(2048)).toBe('2.0 KB')
    expect(formatBytes(5 * 1024 * 1024)).toBe('5.00 MB')
    expect(formatBytes(3 * 1024 * 1024 * 1024)).toBe('3.00 GB')
  })

  it('formats coordinates and tolerates missing values', () => {
    expect(formatCoordinate(33.1, -96.7)).toBe('33.100, -96.700')
    expect(formatCoordinate(null, -96.7)).toBe('n/a')
    expect(formatCoordinate(undefined, undefined)).toBe('n/a')
  })
})

describe('CSV export', () => {
  it('quotes and doubles embedded quotes', () => {
    expect(toCsvCell('say "hi"')).toBe('"say ""hi"""')
  })

  it.each(['=HYPERLINK("http://evil")', '+1+1', '-2+3', '@SUM(A1)', '\tcmd'])('neutralises formula-looking text %j', (value) => {
    expect(toCsvCell(value).startsWith(`"'`)).toBe(true)
  })

  it('leaves negative numbers as numbers', () => {
    expect(toCsvCell(-96.7)).toBe('"-96.7"')
  })

  it('writes empty cells for missing values', () => {
    expect(toCsvCell(undefined)).toBe('""')
  })

  it('builds a header row and one row per track', () => {
    const csv = buildTracksCsv([track({ aircraftIdentifier: 'A1B2C3', callsign: '=cmd()', latitude: 33.1, longitude: -96.7 })])
    const lines = csv.split('\r\n')

    expect(lines).toHaveLength(2)
    expect(lines[0]).toContain('"hex","callsign"')
    expect(lines[1]).toContain(`"A1B2C3","'=cmd()"`)
    expect(lines[1]).toContain('"33.1","-96.7"')
  })
})

describe('track list updates', () => {
  it('sorts by callsign, falling back to the identifier', () => {
    const sorted = sortAircraftTracks([
      track({ aircraftIdentifier: 'C00000' }),
      track({ aircraftIdentifier: 'A00000', callsign: 'ZZZ1' }),
      track({ aircraftIdentifier: 'B00000', callsign: 'AAA1' }),
    ])

    expect(sorted.map((item) => item.aircraftIdentifier)).toEqual(['B00000', 'C00000', 'A00000'])
  })

  it('merges a batch, replacing tracks by identifier', () => {
    const current = [track({ aircraftIdentifier: 'A00000', callsign: 'AAA1', altitudeFeet: 1000 })]
    const merged = mergeAircraftTracks(current, [
      track({ aircraftIdentifier: 'A00000', callsign: 'AAA1', altitudeFeet: 2000 }),
      track({ aircraftIdentifier: 'B00000', callsign: 'BBB1' }),
    ])

    expect(merged).toHaveLength(2)
    expect(merged[0].altitudeFeet).toBe(2000)
    expect(merged[1].aircraftIdentifier).toBe('B00000')
  })

  it('returns the same array for an empty batch so React can skip a render', () => {
    const current = [track({ aircraftIdentifier: 'A00000' })]
    expect(mergeAircraftTracks(current, [])).toBe(current)
  })
})
