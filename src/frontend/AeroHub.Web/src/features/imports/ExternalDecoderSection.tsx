import { useState } from 'react'
import { apiPath, failureMessage, send } from '../../api/http.ts'
import { useLiveStores } from '../../realtime/LiveStoresContext.ts'
import { logActivity } from '../../realtime/liveStores.ts'
import { refresh, refreshInOrder } from '../../realtime/refresh.ts'
import { useStore } from '../../realtime/store.ts'
import type { SourceState } from '../../types.ts'
import type { DecoderLaunch } from './DecoderLaunchForm.tsx'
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
        throw new Error(await failureMessage(response, 'Simulation failed'))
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

  /** Start or stop a launched decoder; state changes also arrive over the hub. */
  async function control(processId: string, action: 'start' | 'stop', launch?: DecoderLaunch) {
    setStateText(`${action === 'start' ? 'Starting' : 'Stopping'} ${processId}`)

    try {
      const response = action === 'start'
        ? await send(apiPath`/api/external-decoders/${processId}/start`, launch)
        : await send(apiPath`/api/external-decoders/${processId}/stop`)

      if (!response.ok) {
        throw new Error(await failureMessage(response, `${processId} ${action} failed`))
      }

      const process = (await response.json()) as { state: SourceState }
      const message = `${processId}: ${process.state}`
      setStateText(message)
      logActivity(live, `external process ${message}`)
      await refreshInOrder(live, [refresh.externalProcesses, refresh.externalDiagnostics])
    } catch (error) {
      const message = error instanceof Error ? error.message : `${processId} ${action} failed`
      setStateText(message)
      logActivity(live, `external process ${action} failed: ${message}`)
    }
  }

  return (
    <ExternalDecoderPanel
      processes={processes}
      diagnostics={diagnostics}
      stateText={stateText}
      onSimulate={simulate}
      onStart={(processId, launch) => void control(processId, 'start', launch)}
      onStop={(processId) => void control(processId, 'stop')}
    />
  )
}
