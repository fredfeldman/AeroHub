import { useState } from 'react'
import { apiPath, failureMessage, send } from '../../api/http.ts'
import { useLiveStores } from '../../realtime/LiveStoresContext.ts'
import { logActivity } from '../../realtime/liveStores.ts'
import { refresh, refreshInOrder } from '../../realtime/refresh.ts'
import { useStore } from '../../realtime/store.ts'
import type { HardwareSource, RtlTcpOptions, SourceState } from '../../types.ts'
import { HardwareSourcePanel } from './HardwareSourcePanel.tsx'

const refreshHardware = [refresh.hardwareSources, refresh.hardwareDiagnostics]

export function HardwareSection() {
  const live = useLiveStores()
  const sources = useStore(live.hardwareSources)
  const diagnostics = useStore(live.hardwareDiagnostics)
  const [actionState, setActionState] = useState('Idle')

  /** Starts a source; rtl_tcp comes with its connection and tuning from the form. */
  async function start(source: HardwareSource, rtlTcp?: RtlTcpOptions) {
    setActionState(rtlTcp ? `Connecting to rtl_tcp at ${rtlTcp.host}:${rtlTcp.port}` : `Starting ${source.name}`)

    try {
      const response = await send('/api/hardware-sources/start', rtlTcp
        ? {
            sourceId: source.id,
            decoderId: 'wideband-rf-monitor',
            sampleRateHz: rtlTcp.sampleRateHz,
            bandwidthHz: Math.min(rtlTcp.sampleRateHz, source.capabilities.maximumBandwidthHz),
            frequencyMHz: rtlTcp.frequencyMHz,
            requiresExclusiveOwnership: true,
            host: rtlTcp.host,
            port: rtlTcp.port,
            gainDb: rtlTcp.gainDb,
          }
        : {
            sourceId: source.id,
            decoderId: 'file-audio-acars',
            sampleRateHz: 48000,
            bandwidthHz: 24000,
            frequencyMHz: 136.8,
            requiresExclusiveOwnership: true,
          })

      if (!response.ok) {
        throw new Error(await failureMessage(response, 'Source start failed'))
      }

      const updated = (await response.json()) as HardwareSource
      setActionState(`${updated.name}: ${updated.state}`)
      await refreshInOrder(live, refreshHardware)
    } catch (error) {
      setActionState(error instanceof Error ? error.message : 'Source start failed')
    }
  }

  async function stop(sourceId: string) {
    setActionState(`Stopping ${sourceId}`)

    try {
      const response = await send(apiPath`/api/hardware-sources/${sourceId}/stop`)

      if (!response.ok) {
        throw new Error(await failureMessage(response, 'Source stop failed'))
      }

      const updated = (await response.json()) as HardwareSource
      setActionState(`${updated.name}: ${updated.state}`)
      await refreshInOrder(live, refreshHardware)
    } catch (error) {
      setActionState(error instanceof Error ? error.message : 'Source stop failed')
    }
  }

  async function simulate(sourceId: string, scenario: string) {
    if (scenario === 'failure' && !window.confirm(`Simulate a failure for ${sourceId}? This will mark the source degraded/offline.`)) {
      return
    }

    setActionState(`${sourceId}: ${scenario}`)

    try {
      const response = await send(apiPath`/api/hardware-sources/${sourceId}/simulate/${scenario}`)

      if (!response.ok) {
        throw new Error(await failureMessage(response, 'Source simulation failed'))
      }

      const result = (await response.json()) as { sourceId: string; scenario: string; state: SourceState }
      const message = `${result.sourceId}: ${result.state} after ${result.scenario}`
      setActionState(message)
      logActivity(live, `hardware source ${message}`)
      await refreshInOrder(live, refreshHardware)
    } catch (error) {
      const message = error instanceof Error ? error.message : 'Source simulation failed'
      setActionState(message)
      logActivity(live, `hardware source simulation failed: ${message}`)
    }
  }

  return <HardwareSourcePanel sources={sources} diagnostics={diagnostics} actionState={actionState} onStart={start} onStop={stop} onSimulate={simulate} />
}
