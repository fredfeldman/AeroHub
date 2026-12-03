import { useState } from 'react'
import { apiPath, send } from '../../api/http.ts'
import { useLiveStores } from '../../realtime/LiveStoresContext.ts'
import { refresh } from '../../realtime/refresh.ts'
import { useStore } from '../../realtime/store.ts'
import { FeederSection } from '../feeders/FeederSection.tsx'
import { HardwareSection } from '../hardware/HardwareSection.tsx'
import { SpectrumCanvas } from './SpectrumCanvas.tsx'
import { WaterfallCanvas } from './WaterfallCanvas.tsx'
import './rf.css'

function StreamStateBadge() {
  const metrics = useStore(useLiveStores().streamMetrics)
  return <span>{metrics?.state ?? 'Offline'}</span>
}

export function LiveRfPanel() {
  const live = useLiveStores()
  const [streamState, setStreamState] = useState('Idle')

  async function replaySyntheticStream(speedMultiplier: number) {
    setStreamState(`Replaying ${speedMultiplier}x`)

    try {
      const response = await send(apiPath`/api/streams/synthetic/replay?speedMultiplier=${speedMultiplier}`)

      if (!response.ok) {
        throw new Error(`Synthetic replay failed with ${response.status}`)
      }

      const result = (await response.json()) as { spectrumFramesProduced: number; waterfallRowsProduced: number }
      setStreamState(`${speedMultiplier}x replay: ${result.spectrumFramesProduced} spectrum / ${result.waterfallRowsProduced} waterfall`)
      await refresh.streamMetrics(live)
    } catch (error) {
      setStreamState(error instanceof Error ? error.message : 'Synthetic replay failed')
    }
  }

  return (
    <article className="panel spectrum" id="live-rf">
      <div className="panel-heading">
        <h2>Live RF</h2>
        <StreamStateBadge />
      </div>
      <div className="stream-actions" aria-label="Synthetic RF replay controls">
        {[1, 5, 20].map((speedMultiplier) => (
          <button key={speedMultiplier} className="action compact-action" type="button" onClick={() => replaySyntheticStream(speedMultiplier)}>
            Replay {speedMultiplier}x
          </button>
        ))}
      </div>
      <p className="panel-copy status-line">{streamState}</p>
      <SpectrumCanvas stream={live.rf} />
      <WaterfallCanvas stream={live.rf} />
      <HardwareSection />
      <FeederSection />
    </article>
  )
}
