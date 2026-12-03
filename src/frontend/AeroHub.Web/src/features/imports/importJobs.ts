import { apiPath, send } from '../../api/http.ts'
import { useLiveStores } from '../../realtime/LiveStoresContext.ts'
import type { LiveStores } from '../../realtime/liveStores.ts'
import { refresh, refreshInOrder } from '../../realtime/refresh.ts'
import { useStore } from '../../realtime/store.ts'

type ImportResult = { acceptedRecords: number; rejectedRecords: number }

export type ImportJob = {
  /** Which status line the job reports to. */
  statusKey: string
  importId: string
  pending: string
  failure: string
  describe(result: ImportResult): string
  /** Slices to re-read afterwards, in order, before the shared import/storage refresh. */
  refreshes: Array<(live: LiveStores) => Promise<void>>
}

export const IMPORT_JOBS = {
  acars: {
    statusKey: 'acars',
    importId: 'local-acars-ndjson',
    pending: 'Importing NDJSON',
    failure: 'Import failed',
    describe: (result) => `${result.acceptedRecords} accepted / ${result.rejectedRecords} quarantined`,
    refreshes: [refresh.messages],
  },
  adsb: {
    statusKey: 'adsb',
    importId: 'local-adsb-readsb-json',
    pending: 'Importing ADS-B',
    failure: 'ADS-B import failed',
    describe: (result) => `${result.acceptedRecords} tracks / ${result.rejectedRecords} quarantined`,
    refreshes: [refresh.aircraftTracks],
  },
  remoteId: {
    statusKey: 'remote-id',
    importId: 'local-remote-id-json',
    pending: 'Importing Remote ID reports',
    failure: 'Remote ID import failed',
    describe: (result) => `${result.acceptedRecords} drone tracks / ${result.rejectedRecords} quarantined`,
    refreshes: [refresh.aircraftTracks, refresh.remoteIdObservations],
  },
  satcom: {
    statusKey: 'satcom',
    importId: 'sample-satcom-json',
    pending: 'Importing SATCOM',
    failure: 'SATCOM import failed',
    describe: (result) => `${result.acceptedRecords} accepted / ${result.rejectedRecords} quarantined`,
    refreshes: [refresh.messages, refresh.aircraftTracks],
  },
  radiosonde: {
    statusKey: 'radiosonde',
    importId: 'local-radiosonde-json',
    pending: 'Importing RadioSonde telemetry',
    failure: 'RadioSonde import failed',
    describe: (result) => `${result.acceptedRecords} sondes / ${result.rejectedRecords} quarantined`,
    refreshes: [refresh.sondeTracks],
  },
} satisfies Record<string, ImportJob>

/** dumphfdl and dumpvdl2 share one status line. */
export function externalDecoderImportJob(importId: string, label: string): ImportJob {
  return {
    statusKey: 'external',
    importId,
    pending: `Importing ${label}`,
    failure: `${label} import failed`,
    describe: (result) => `${label}: ${result.acceptedRecords} accepted / ${result.rejectedRecords} quarantined`,
    refreshes: [refresh.messages],
  }
}

function setStatus(live: LiveStores, key: string, text: string) {
  live.importStatus.set((current) => ({ ...current, [key]: text }))
}

export async function runImport(live: LiveStores, job: ImportJob) {
  setStatus(live, job.statusKey, job.pending)

  try {
    const response = await send(apiPath`/api/imports/${job.importId}/start`)

    if (!response.ok) {
      throw new Error(`${job.failure} with ${response.status}`)
    }

    setStatus(live, job.statusKey, job.describe((await response.json()) as ImportResult))
    await refreshInOrder(live, [...job.refreshes, refresh.imports, refresh.importDiagnostics, refresh.storage])
  } catch (error) {
    setStatus(live, job.statusKey, error instanceof Error ? error.message : job.failure)
  }
}

export function useImportStatus(statusKey: string) {
  return useStore(useLiveStores().importStatus)[statusKey] ?? 'Idle'
}
