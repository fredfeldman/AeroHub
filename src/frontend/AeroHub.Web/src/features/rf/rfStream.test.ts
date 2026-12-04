import { describe, expect, it, vi } from 'vitest'
import type { SpectrumFrame, WaterfallRow } from '../../types.ts'
import { createRfStream, subscribeAnimated } from './rfStream.ts'

const row = (sequence: number) => ({ sequence, intensities: [sequence] }) as unknown as WaterfallRow
const frame = (sequence: number) => ({ sequence, bins: [] }) as unknown as SpectrumFrame

describe('createRfStream', () => {
  it('keeps the latest frame and notifies subscribers', () => {
    const stream = createRfStream()
    const listener = vi.fn()
    stream.subscribe(listener)

    stream.pushFrame(frame(1))
    stream.pushFrame(frame(2))

    expect(stream.getFrame()?.sequence).toBe(2)
    expect(listener).toHaveBeenCalledTimes(2)
  })

  it('keeps only the newest waterfall rows', () => {
    const stream = createRfStream(3)

    stream.pushRows([row(1), row(2)])
    stream.pushRows([row(3), row(4)])

    expect(stream.getRows().map((item) => item.sequence)).toEqual([2, 3, 4])
  })

  it('ignores empty row batches', () => {
    const stream = createRfStream()
    const listener = vi.fn()
    stream.subscribe(listener)

    stream.pushRows([])

    expect(listener).not.toHaveBeenCalled()
  })

  it('stops notifying after unsubscribe', () => {
    const stream = createRfStream()
    const listener = vi.fn()
    const unsubscribe = stream.subscribe(listener)

    unsubscribe()
    stream.pushFrame(frame(1))

    expect(listener).not.toHaveBeenCalled()
  })
})

describe('subscribeAnimated', () => {
  it('draws once immediately, then at most once per animation frame', () => {
    const callbacks: FrameRequestCallback[] = []
    vi.stubGlobal('requestAnimationFrame', (callback: FrameRequestCallback) => callbacks.push(callback))
    vi.stubGlobal('cancelAnimationFrame', vi.fn())

    const stream = createRfStream()
    const draw = vi.fn()
    const stop = subscribeAnimated(stream, draw)

    expect(draw).toHaveBeenCalledTimes(1)

    for (let i = 0; i < 50; i++) {
      stream.pushFrame(frame(i))
    }

    expect(callbacks).toHaveLength(1)
    callbacks[0](0)
    expect(draw).toHaveBeenCalledTimes(2)

    stop()
    stream.pushFrame(frame(99))
    expect(callbacks).toHaveLength(1)
    vi.unstubAllGlobals()
  })
})
