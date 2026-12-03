import { useState } from 'react'
import { apiPath, send } from '../../api/http.ts'
import { useLiveStores } from '../../realtime/LiveStoresContext.ts'
import { logActivity } from '../../realtime/liveStores.ts'
import { refresh, refreshInOrder } from '../../realtime/refresh.ts'
import { useStore } from '../../realtime/store.ts'
import type { SourceState } from '../../types.ts'
import { ExternalDecoderPanel } from './ExternalDecoderPanel.tsx'

export function ExternalDecoderSection() {
  const live = useLiveStores()
  const processes = useStore(live.externalProcesses)
  const diagnostics = useStore(live.externalDiagnostics)
  const [stateText, setStateText] = useState('Idle')

  async function simulate(processId: string, scenario: string) {
    if ((scenario === 'crash' || scenario === 'restart-limit') && !window.confirm(`Simulate "${scenario}" for ${processId}? This will affect its restart count and health state.`)) {
      return
    }

    setStateText(`${processId}: ${scenario}`)

    try {
      const response = await send(apiPath`/api/external-decoders/${processId}/simulate/${scenario}`)

      if (!response.ok) {
        throw new Error(`Simulation failed with ${response.status}`)
      }

      const result = (await response.json()) as { processId: string; scenario: string; state: SourceState; restartCount: number }
      const message = `${result.processId}: ${result.state} after ${result.scenario}`
      setStateText(message)
      logActivity(live, `external process ${message}`)
      await refreshInOrder(live, [refresh.externalProcesses, refresh.externalDiagnostics])
    } catch (error) {
      const message = error instanceof Error ? error.message : 'Simulation failed'
      setStateText(message)
      logActivity(live, `external process simulation failed: ${message}`)
    }
  }

  return <ExternalDecoderPanel processes={processes} diagnostics={diagnostics} stateText={stateText} onSimulate={simulate} />
}
