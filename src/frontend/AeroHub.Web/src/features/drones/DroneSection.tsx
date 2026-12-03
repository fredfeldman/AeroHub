import { useLiveStores } from '../../realtime/LiveStoresContext.ts'
import { useStore } from '../../realtime/store.ts'
import { IMPORT_JOBS, runImport, useImportStatus } from '../imports/importJobs.ts'
import { CommercialDronePanel } from './CommercialDronePanel.tsx'

export function DroneSection() {
  const live = useLiveStores()
  const tracks = useStore(live.aircraftTracks)
  const observations = useStore(live.remoteIdObservations)
  const actionState = useImportStatus(IMPORT_JOBS.remoteId.statusKey)
  return <CommercialDronePanel tracks={tracks} observations={observations} actionState={actionState} onStartImport={() => runImport(live, IMPORT_JOBS.remoteId)} />
}
