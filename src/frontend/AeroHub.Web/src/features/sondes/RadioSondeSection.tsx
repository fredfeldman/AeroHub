import { useLiveStores } from '../../realtime/LiveStoresContext.ts'
import { useStore } from '../../realtime/store.ts'
import { IMPORT_JOBS, runImport, useImportStatus } from '../imports/importJobs.ts'
import { RadioSondePanel } from './RadioSondePanel.tsx'

export function RadioSondeSection() {
  const live = useLiveStores()
  const sondes = useStore(live.sondeTracks)
  const actionState = useImportStatus(IMPORT_JOBS.radiosonde.statusKey)
  return <RadioSondePanel sondes={sondes} actionState={actionState} onStartImport={() => runImport(live, IMPORT_JOBS.radiosonde)} />
}
