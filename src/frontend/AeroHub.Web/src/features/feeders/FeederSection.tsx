import { useState } from 'react'
import { apiPath, send } from '../../api/http.ts'
import { useLiveStores } from '../../realtime/LiveStoresContext.ts'
import { refresh, refreshInOrder } from '../../realtime/refresh.ts'
import { useStore } from '../../realtime/store.ts'
import { FeederPanel } from './FeederPanel.tsx'

const refreshFeeders = [refresh.feeders, refresh.feederDiagnostics]

export function FeederSection() {
  const live = useLiveStores()
  const feeders = useStore(live.feeders)
  const diagnostics = useStore(live.feederDiagnostics)
  const [actionState, setActionState] = useState('Idle')

  async function run(pending: string, done: string, failure: string, request: () => Promise<Response>) {
    setActionState(pending)

    try {
      const response = await request()

      if (!response.ok) {
        throw new Error(`${failure} with ${response.status}`)
      }

      setActionState(done)
      await refreshInOrder(live, refreshFeeders)
    } catch (error) {
      setActionState(error instanceof Error ? error.message : failure)
    }
  }

  return (
    <FeederPanel
      feeders={feeders}
      diagnostics={diagnostics}
      actionState={actionState}
      onStart={(feederId) => run(`Starting ${feederId}`, 'Feeder started', 'Feeder start failed', () => send('/api/feeders/start', { feederId }))}
      onStop={(feederId) => run(`Stopping ${feederId}`, 'Feeder stopped', 'Feeder stop failed', () => send(apiPath`/api/feeders/${feederId}/stop`))}
      onTest={(feederId) => run(`Sending test frame to ${feederId}`, 'Test frame sent', 'Feeder test failed', () => send(apiPath`/api/feeders/${feederId}/test`))}
    />
  )
}
