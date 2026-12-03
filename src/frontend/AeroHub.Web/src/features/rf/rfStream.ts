import type { SpectrumFrame, WaterfallRow } from '../../types.ts'

export const MAX_WATERFALL_ROWS = 80

/**
 * Holds the live spectrum frame and waterfall rows outside React state. They arrive many
 * times a second; keeping them in App state re-rendered the whole console on every frame.
 * The canvases subscribe here and repaint themselves instead.
 */
export type RfStream = {
  getFrame(): SpectrumFrame | null
  getRows(): readonly WaterfallRow[]
  pushFrame(frame: SpectrumFrame): void
  pushRows(rows: readonly WaterfallRow[]): void
  subscribe(listener: () => void): () => void
}

export function createRfStream(maxRows = MAX_WATERFALL_ROWS): RfStream {
  let frame: SpectrumFrame | null = null
  let rows: WaterfallRow[] = []
  const listeners = new Set<() => void>()

  const notify = () => listeners.forEach((listener) => listener())

  return {
    getFrame: () => frame,
    getRows: () => rows,
    pushFrame(next) {
      frame = next
      notify()
    },
    pushRows(next) {
      if (next.length === 0) {
        return
      }

      rows = [...rows, ...next].slice(-maxRows)
      notify()
    },
    subscribe(listener) {
      listeners.add(listener)
      return () => {
        listeners.delete(listener)
      }
    },
  }
}

/**
 * Subscribes a draw callback to the stream, painting at most once per animation frame no
 * matter how many updates arrive in between, and once immediately for the current state.
 */
export function subscribeAnimated(stream: RfStream, draw: () => void): () => void {
  let pending = 0

  draw()

  const unsubscribe = stream.subscribe(() => {
    if (pending === 0) {
      pending = requestAnimationFrame(() => {
        pending = 0
        draw()
      })
    }
  })

  return () => {
    unsubscribe()

    if (pending !== 0) {
      cancelAnimationFrame(pending)
    }
  }
}
