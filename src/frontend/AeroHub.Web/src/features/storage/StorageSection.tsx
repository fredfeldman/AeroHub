import { useState } from 'react'
import { send } from '../../api/http.ts'
import { useLiveStores } from '../../realtime/LiveStoresContext.ts'
import { logActivity } from '../../realtime/liveStores.ts'
import { refresh } from '../../realtime/refresh.ts'
import { useStore } from '../../realtime/store.ts'
import { StorageHistory } from './StorageHistory.tsx'
import './storage.css'

const STORAGE_HISTORY = 4

export function StorageSection() {
  const live = useLiveStores()
  const operator = useStore(live.operatorDiagnostics)
  const [actionState, setActionState] = useState('Idle')
  const [history, setHistory] = useState<string[]>([])

  function recordAction(message: string) {
    setActionState(message)
    setHistory((current) => [message, ...current].slice(0, STORAGE_HISTORY))
    logActivity(live, `storage: ${message}`)
  }

  async function exportSnapshot() {
    setActionState('Exporting snapshot')

    try {
      const response = await send('/api/storage/export?exportName=manual-snapshot')

      if (!response.ok) {
        throw new Error(`Storage export failed with ${response.status}`)
      }

      const result = (await response.json()) as { messagesExported: number; tracksExported: number; diagnosticsExported: number; remoteIdObservationsExported?: number }
      recordAction(`${result.messagesExported} messages / ${result.tracksExported} tracks / ${result.diagnosticsExported} diagnostics / ${result.remoteIdObservationsExported ?? 0} Remote ID observations exported`)
      await refresh.storage(live)
    } catch (error) {
      setActionState(error instanceof Error ? error.message : 'Storage export failed')
    }
  }

  async function applyRetention() {
    if (!window.confirm('Apply retention now? This permanently deletes expired messages, aircraft tracks, Remote ID observations, and diagnostics.')) {
      return
    }

    setActionState('Applying retention')

    try {
      const response = await send('/api/storage/retention/apply?messageDays=30&trackDays=30&diagnosticDays=14')

      if (!response.ok) {
        throw new Error(`Retention failed with ${response.status}`)
      }

      const result = (await response.json()) as { messagesRemoved: number; tracksRemoved: number; diagnosticsRemoved: number; remoteIdObservationsRemoved?: number }
      recordAction(`${result.messagesRemoved} messages / ${result.tracksRemoved} tracks / ${result.diagnosticsRemoved} diagnostics / ${result.remoteIdObservationsRemoved ?? 0} Remote ID observations removed`)
      await refresh.aircraftTracks(live)
      await refresh.remoteIdObservations(live)
      await refresh.storage(live)
    } catch (error) {
      setActionState(error instanceof Error ? error.message : 'Retention failed')
    }
  }

  return (
    <>
      <div className="storage-actions" aria-label="Storage actions">
        <button className="action compact-action" type="button" onClick={() => refresh.storage(live)}>
          Refresh Storage
        </button>
        <button className="action compact-action" type="button" onClick={exportSnapshot}>
          Export Snapshot
        </button>
        <button className="action compact-action" type="button" onClick={applyRetention}>
          Apply Retention
        </button>
      </div>
      <p className="panel-copy status-line">{actionState}</p>
      {operator ? (
        <div className="panel-copy" aria-label="Operator health summary">
          <strong>{operator.systemHealth}</strong>
          <span> / {operator.environment} / {operator.version}</span>
          {operator.recentWarnings.length > 0 ? (
            <ul className="status-list">
              {operator.recentWarnings.map((warning) => <li key={warning}>{warning}</li>)}
            </ul>
          ) : null}
        </div>
      ) : null}
      <StorageHistory entries={history} />
    </>
  )
}
