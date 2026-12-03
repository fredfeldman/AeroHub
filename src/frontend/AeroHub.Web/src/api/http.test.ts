import { afterEach, describe, expect, it, vi } from 'vitest'
import { apiPath, failureMessage, getJson, requireJson, send } from './http.ts'

afterEach(() => vi.unstubAllGlobals())

function stubFetch(status: number, body: unknown) {
  const fetchMock = vi.fn(async () => new Response(JSON.stringify(body), { status }))
  vi.stubGlobal('fetch', fetchMock)
  return fetchMock
}

describe('apiPath', () => {
  it('encodes interpolated values', () => {
    expect(apiPath`/api/feeders/${'a/b?c#d'}/stop`).toBe('/api/feeders/a%2Fb%3Fc%23d/stop')
    expect(apiPath`/api/wefax/replay?lineCount=${96}&partial=${false}`).toBe('/api/wefax/replay?lineCount=96&partial=false')
  })

  it('leaves literal text alone', () => {
    expect(apiPath`/api/health`).toBe('/api/health')
  })
})

describe('getJson', () => {
  it('returns parsed JSON for 2xx', async () => {
    stubFetch(200, { ok: 1 })
    await expect(getJson('/api/x')).resolves.toEqual({ ok: 1 })
  })

  it('returns null for errors', async () => {
    stubFetch(503, {})
    await expect(getJson('/api/x')).resolves.toBeNull()
  })
})

describe('requireJson', () => {
  it('throws with the status for errors', async () => {
    stubFetch(500, {})
    await expect(requireJson('/api/health')).rejects.toThrow('/api/health failed with 500')
  })
})

describe('send', () => {
  it('posts JSON bodies with a content type', async () => {
    const fetchMock = stubFetch(200, {})
    await send('/api/settings', { a: 1 }, 'PUT')
    expect(fetchMock).toHaveBeenCalledWith('/api/settings', { method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: '{"a":1}' })
  })

  it('posts without a body when none is given', async () => {
    const fetchMock = stubFetch(200, {})
    await send('/api/feeders/x/stop')
    expect(fetchMock).toHaveBeenCalledWith('/api/feeders/x/stop', { method: 'POST' })
  })
})

describe('failureMessage', () => {
  it('prefers the problem detail the backend sent', async () => {
    const response = new Response(JSON.stringify({ title: 'x', status: 400, detail: 'dumphfdl was not found on PATH.' }), { status: 400 })
    expect(await failureMessage(response, 'Start failed')).toBe('dumphfdl was not found on PATH.')
  })

  it('falls back to the status when the body has no detail', async () => {
    expect(await failureMessage(new Response('oops', { status: 502 }), 'Start failed')).toBe('Start failed with 502')
  })
})
