import { describe, expect, it } from 'vitest'
import { createLatestRequest } from './latestRequest.ts'

function deferred<T>() {
  let resolve!: (value: T) => void
  let reject!: (error: unknown) => void
  const promise = new Promise<T>((res, rej) => {
    resolve = res
    reject = rej
  })
  return { promise, resolve, reject }
}

describe('createLatestRequest', () => {
  it('drops a reply that arrives after a newer request started', async () => {
    const run = createLatestRequest()
    const first = deferred<string>()
    const second = deferred<string>()

    const firstResult = run(() => first.promise)
    const secondResult = run(() => second.promise)
    second.resolve('new')
    first.resolve('old')

    expect(await secondResult).toEqual({ current: true, value: 'new' })
    expect(await firstResult).toEqual({ current: false })
  })

  it('swallows a superseded failure but reports the latest one', async () => {
    const run = createLatestRequest()
    const first = deferred<string>()
    const second = deferred<string>()

    const firstResult = run(() => first.promise)
    const secondResult = run(() => second.promise)
    first.reject(new Error('old failure'))
    second.reject(new Error('new failure'))

    expect(await firstResult).toEqual({ current: false })
    await expect(secondResult).rejects.toThrow('new failure')
  })
})
