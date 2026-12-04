import { useState } from 'react'
import { failureMessage, send } from '../../api/http.ts'
import { useLiveStores } from '../../realtime/LiveStoresContext.ts'
import { logActivity } from '../../realtime/liveStores.ts'
import { refresh } from '../../realtime/refresh.ts'
import { useStore } from '../../realtime/store.ts'
import type { RemoteIdFeedForm, RemoteIdFeedStatus } from '../../types.ts'
import { IMPORT_JOBS, runImport, useImportStatus } from '../imports/importJobs.ts'
import { CommercialDronePanel } from './CommercialDronePanel.tsx'

const DEFAULT_FEED_FORM: RemoteIdFeedForm = { baseUrl: '', snapshotPath: '/api/detections', eventsPath: '/events' }

export function DroneSection() {
  const live = useLiveStores()
  const tracks = useStore(live.aircraftTracks)
  const observations = useStore(live.remoteIdObservations)
  const feedStatus = useStore(live.remoteIdFeedStatus)
  const feedDiagnostics = useStore(live.remoteIdFeedDiagnostics)
  const actionState = useImportStatus(IMPORT_JOBS.remoteId.statusKey)
  // null until the operator edits it: until then the form shows the backend's saved feed.
  const [editedForm, setEditedForm] = useState<RemoteIdFeedForm | null>(null)
  const [feedActionState, setFeedActionState] = useState('Idle')
  const feedForm = editedForm ?? (feedStatus
    ? { baseUrl: feedStatus.baseUrl ?? '', snapshotPath: feedStatus.snapshotPath, eventsPath: feedStatus.eventsPath }
    : DEFAULT_FEED_FORM)

  async function connectFeed() {
    setFeedActionState('Connecting to DroneAware feed')

    try {
      const response = await send('/api/remote-id/feed/connect', feedForm)

      if (!response.ok) {
        throw new Error(await failureMessage(response, 'Remote ID feed connect failed'))
      }

      live.remoteIdFeedStatus.set((await response.json()) as RemoteIdFeedStatus)
      setEditedForm(null)
      setFeedActionState('Feed connection requested')
      logActivity(live, `DroneAware: connecting to ${feedForm.baseUrl}`)
      await refresh.remoteIdObservations(live)
      await refresh.aircraftTracks(live)
    } catch (error) {
      const message = error instanceof Error ? error.message : 'Remote ID feed connect failed'
      setFeedActionState(message)
      logActivity(live, `DroneAware connect failed: ${message}`)
    }
  }

  async function disconnectFeed() {
    setFeedActionState('Disconnecting DroneAware feed')

    try {
      const response = await send('/api/remote-id/feed/disconnect')

      if (!response.ok) {
        throw new Error(await failureMessage(response, 'Remote ID feed disconnect failed'))
      }

      live.remoteIdFeedStatus.set((await response.json()) as RemoteIdFeedStatus)
      setFeedActionState('Feed disconnected')
      logActivity(live, 'DroneAware: disconnected')
    } catch (error) {
      const message = error instanceof Error ? error.message : 'Remote ID feed disconnect failed'
      setFeedActionState(message)
      logActivity(live, `DroneAware disconnect failed: ${message}`)
    }
  }

  return (
    <CommercialDronePanel
      tracks={tracks}
      observations={observations}
      actionState={actionState}
      onStartImport={() => runImport(live, IMPORT_JOBS.remoteId)}
      feedStatus={feedStatus}
      feedDiagnostics={feedDiagnostics}
      feedForm={feedForm}
      feedActionState={feedActionState}
      onFeedFormChange={setEditedForm}
      onConnectFeed={connectFeed}
      onDisconnectFeed={disconnectFeed}
    />
  )
}
