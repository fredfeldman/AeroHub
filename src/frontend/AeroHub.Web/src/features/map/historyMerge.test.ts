import { describe, expect, it } from 'vitest'
import { expiredHistoryIds, mergeHistoryEntries } from './historyMerge.ts'

describe('mergeHistoryEntries', () => {
  it('puts the saved positions before the ones gathered since page load', () => {
    const merged = mergeHistoryEntries([{ atUtc: 30 }, { atUtc: 40 }], [{ atUtc: 10 }, { atUtc: 20 }, { atUtc: 30 }], 300)

    expect(merged.map((entry) => entry.atUtc)).toEqual([10, 20, 30, 40])
  })

  it('keeps the newest points when over the limit', () => {
    const merged = mergeHistoryEntries([{ atUtc: 40 }], [{ atUtc: 10 }, { atUtc: 20 }, { atUtc: 30 }], 2)

    expect(merged.map((entry) => entry.atUtc)).toEqual([30, 40])
  })
})

describe('expiredHistoryIds', () => {
  it('forgets aircraft that are gone and haven\'t moved since the cutoff', () => {
    const history = new Map([
      ['GONE', [{ atUtc: 10 }]],
      ['RECENT', [{ atUtc: 90 }]],
      ['SHOWN', [{ atUtc: 10 }]],
    ])

    expect(expiredHistoryIds(history, new Set(['SHOWN']), 50)).toEqual(['GONE'])
  })
})
