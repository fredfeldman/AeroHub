import { afterEach, describe, expect, it, vi } from 'vitest'
import { createLiveStores } from '../../realtime/liveStores.ts'
import { externalDecoderImportJob, IMPORT_JOBS, MAXIMUM_UPLOAD_BYTES, runImport } from './importJobs.ts'

function stubFetch(handler: (url: string, init?: RequestInit) => Response) {
  const calls: string[] = []
  vi.stubGlobal('fetch', vi.fn(async (url: string, init?: RequestInit) => {
    calls.push(url)
    return handler(url, init)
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

    expect(live.importStatus.get()['remote-id']).toBe('2 observations retained / 3 quarantined')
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

  it('uploads a chosen file as the request body and reports it the same way', async () => {
    const live = createLiveStores()
    const file = new File(['{}\n'], 'my tracks.ndjson')
    let body: unknown
    const calls = stubFetch((url, init) => {
      if (url.includes('/upload')) {
        body = init?.body
        return json({ acceptedRecords: 4, rejectedRecords: 1 })
      }

      return json([])
    })

    await runImport(live, IMPORT_JOBS.adsb, file)

    expect(calls[0]).toBe('/api/imports/local-adsb-readsb-json/upload?fileName=my%20tracks.ndjson')
    expect(body).toBe(file)
    expect(live.importStatus.get().adsb).toBe('4 tracks / 1 quarantined')
  })

  it('refuses a file over the upload limit without sending it', async () => {
    const live = createLiveStores()
    const calls = stubFetch(() => json({}))
    const file = new File(['x'], 'huge.ndjson')
    Object.defineProperty(file, 'size', { value: MAXIMUM_UPLOAD_BYTES + 1 })

    await runImport(live, IMPORT_JOBS.acars, file)

    expect(calls).toHaveLength(0)
    expect(live.importStatus.get().acars).toBe('huge.ndjson is larger than the 64 MB import limit')
  })
})
