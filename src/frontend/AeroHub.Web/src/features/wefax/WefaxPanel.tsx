import { useRef, useState } from 'react'
import { apiPath, failureMessage, send } from '../../api/http.ts'
import { createLatestRequest } from '../../api/latestRequest.ts'
import { useLiveStores } from '../../realtime/LiveStoresContext.ts'
import { refresh } from '../../realtime/refresh.ts'
import { useStore } from '../../realtime/store.ts'
import type { WefaxDecoderState, WefaxSyncState } from '../../types.ts'
import { WefaxCanvas } from './WefaxCanvas.tsx'
import { WefaxStatus } from './WefaxStatus.tsx'
import './wefax.css'

export function WefaxPanel() {
  const live = useLiveStores()
  const state = useStore(live.wefaxState)
  const lines = useStore(live.wefaxLines)
  const { isInverted, slantCorrection } = useStore(live.wefaxControls)
  const [replayState, setReplayState] = useState('Idle')
  const [controlsError, setControlsError] = useState<string | null>(null)
  const latestControls = useRef(createLatestRequest())

  async function replay(partial: boolean) {
    setReplayState(partial ? 'Replaying partial WEFAX' : 'Replaying WEFAX')
    live.wefaxLines.set([])

    try {
      const response = await send(apiPath`/api/wefax/replay?lineCount=${partial ? 48 : 96}&partial=${partial}`)

      if (!response.ok) {
        throw new Error(`WEFAX replay failed with ${response.status}`)
      }

      const result = (await response.json()) as { linesPublished: number; finalSyncState: WefaxSyncState; isPartial: boolean }
      setReplayState(`${result.linesPublished} lines / ${result.finalSyncState}${result.isPartial ? ' / partial' : ''}`)
      await refresh.wefaxState(live)
    } catch (error) {
      setReplayState(error instanceof Error ? error.message : 'WEFAX replay failed')
    }
  }

  async function updateControls(nextInverted: boolean, nextSlant: number) {
    live.wefaxControls.set({ isInverted: nextInverted, slantCorrection: nextSlant })
    live.wefaxControlsPending.set((pending) => pending + 1)

    // Dragging the slider sends a request per step; only the last one's reply is applied.
    try {
      const result = await latestControls.current(async () => {
        const response = await send(apiPath`/api/wefax/controls?isInverted=${nextInverted}&slantCorrection=${nextSlant}`)

        if (!response.ok) {
          throw new Error(await failureMessage(response, 'Could not change the WEFAX controls'))
        }

        return (await response.json()) as WefaxDecoderState
      })

      if (result.current) {
        live.wefaxState.set(result.value)
        setControlsError(null)
      }
    } catch (error) {
      setControlsError(error instanceof Error ? error.message : 'Could not change the WEFAX controls')
    } finally {
      live.wefaxControlsPending.set((pending) => pending - 1)
    }
  }

  return (
    <article className="panel wefax-panel" id="wefax">
      <div className="panel-heading">
        <h2>WEFAX</h2>
        <span>{state?.syncState ?? 'Searching'}</span>
      </div>
      <div className="stream-actions" aria-label="WEFAX replay controls">
        <button className="action compact-action" type="button" onClick={() => replay(false)}>
          Replay WEFAX
        </button>
        <button className="action compact-action" type="button" onClick={() => replay(true)}>
          Replay Partial
        </button>
      </div>
      <p className="panel-copy status-line">{replayState}</p>
      <div className="wefax-controls">
        <label>
          <input type="checkbox" checked={isInverted} onChange={(event) => updateControls(event.target.checked, slantCorrection)} />
          Invert
        </label>
        <label>
          Slant
          <input type="range" min="-3" max="3" step="0.5" value={slantCorrection} onChange={(event) => updateControls(isInverted, Number(event.target.value))} />
        </label>
        <button className="action compact-action" type="button" onClick={() => updateControls(false, 0)}>
          Resync
        </button>
      </div>
      {controlsError ? (
        <p className="panel-copy status-line" role="alert">
          {controlsError}
        </p>
      ) : null}
      <WefaxCanvas lines={lines} />
      <WefaxStatus state={state} />
    </article>
  )
}
