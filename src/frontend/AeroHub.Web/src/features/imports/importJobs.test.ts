import { afterEach, describe, expect, it, vi } from 'vitest'
import { createLiveStores } from '../../realtime/liveStores.ts'
import { externalDecoderImportJob, IMPORT_JOBS, runImport } from './importJobs.ts'

function stubFetch(handler: (url: string) => Response) {
  const calls: string[] = []
  vi.stubGlobal('fetch', vi.fn(async (url: string) => {
    calls.push(url)
    return handler(url)
  }))
  return calls
}

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

afterEach(() => {
  vi.unstubAllGlobals()
})

describe('runImport', () => {
  it('reports the result and refreshes the job slices before imports and storage', async () => {
    const live = createLiveStores()
    const calls = stubFetch((url) => (url.endsWith('/start') ? json({ acceptedRecords: 2, rejectedRecords: 3 }) : json([])))

    await runImport(live, IMPORT_JOBS.remoteId)

    expect(live.importStatus.get()['remote-id']).toBe('2 drone tracks / 3 quarantined')
    expect(calls).toEqual([
      '/api/imports/local-remote-id-json/start',
      '/api/aircraft',
      '/api/remote-id/observations?limit=100',
      '/api/imports',
      '/api/imports/diagnostics',
      '/api/storage',
      '/api/diagnostics/operator',
    ])
  })

  it('shows the failure and skips the refreshes when the start request fails', async () => {
    const live = createLiveStores()
    const calls = stubFetch(() => json({}, 409))

    await runImport(live, IMPORT_JOBS.adsb)

    expect(live.importStatus.get().adsb).toBe('ADS-B import failed with 409')
    expect(calls).toHaveLength(1)
  })

  it('gives dumphfdl and dumpvdl2 one shared status line', async () => {
    const live = createLiveStores()
    stubFetch((url) => (url.endsWith('/start') ? json({ acceptedRecords: 1, rejectedRecords: 0 }) : json([])))

    await runImport(live, externalDecoderImportJob('sample-dumpvdl2-json', 'dumpvdl2'))

    expect(live.importStatus.get().external).toBe('dumpvdl2: 1 accepted / 0 quarantined')
  })
})
