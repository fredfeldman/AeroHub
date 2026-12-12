import { useState } from 'react'
import { failureMessage, send } from '../../api/http.ts'
import { useLiveStores } from '../../realtime/LiveStoresContext.ts'
import { logActivity } from '../../realtime/liveStores.ts'
import { refresh } from '../../realtime/refresh.ts'
import { useStore } from '../../realtime/store.ts'
import type { SondeFeedStatus } from '../../types.ts'
import { IMPORT_JOBS, runImport, useImportStatus } from '../imports/importJobs.ts'
import { RadioSondePanel } from './RadioSondePanel.tsx'

/** StratoTrace's default feed address when it runs on this computer. */
export const DEFAULT_STRATOTRACE_FEED_URL = 'http://localhost:5158'

export function RadioSondeSection() {
  const live = useLiveStores()
  const sondes = useStore(live.sondeTracks)
  const feedStatus = useStore(live.sondeFeedStatus)
  const feedDiagnostics = useStore(live.sondeFeedDiagnostics)
  const actionState = useImportStatus(IMPORT_JOBS.radiosonde.statusKey)
  // null until the operator edits it: until then the field shows the backend's saved feed.
  const [editedUrl, setEditedUrl] = useState<string | null>(null)
  const [feedActionState, setFeedActionState] = useState('Idle')
  const feedUrl = editedUrl ?? feedStatus?.baseUrl ?? DEFAULT_STRATOTRACE_FEED_URL

  async function connectFeed() {
    setFeedActionState('Connecting to StratoTrace')

    try {
      const response = await send('/api/sondes/feed/connect', { baseUrl: feedUrl.trim() })

      if (!response.ok) {
        throw new Error(await failureMessage(response, 'StratoTrace feed connect failed'))
      }

      live.sondeFeedStatus.set((await response.json()) as SondeFeedStatus)
      setEditedUrl(null)
      setFeedActionState('Feed connection requested')
      logActivity(live, `StratoTrace: connecting to ${feedUrl.trim()}`)
      await refresh.sondeTracks(live)
    } catch (error) {
      const message = error instanceof Error ? error.message : 'StratoTrace feed connect failed'
      setFeedActionState(message)
      logActivity(live, `StratoTrace connect failed: ${message}`)
    }
  }

  async function disconnectFeed() {
    setFeedActionState('Disconnecting StratoTrace feed')

    try {
      const response = await send('/api/sondes/feed/disconnect')

      if (!response.ok) {
        throw new Error(await failureMessage(response, 'StratoTrace feed disconnect failed'))
      }

      live.sondeFeedStatus.set((await response.json()) as SondeFeedStatus)
      setFeedActionState('Feed disconnected')
      logActivity(live, 'StratoTrace: disconnected')
    } catch (error) {
      const message = error instanceof Error ? error.message : 'StratoTrace feed disconnect failed'
      setFeedActionState(message)
      logActivity(live, `StratoTrace disconnect failed: ${message}`)
    }
  }

  return (
    <RadioSondePanel
      sondes={sondes}
      actionState={actionState}
      onStartImport={() => runImport(live, IMPORT_JOBS.radiosonde)}
      feedStatus={feedStatus}
      feedDiagnostics={feedDiagnostics}
      feedUrl={feedUrl}
      feedActionState={feedActionState}
      onFeedUrlChange={setEditedUrl}
      onConnectFeed={connectFeed}
      onDisconnectFeed={disconnectFeed}
    />
  )
}
