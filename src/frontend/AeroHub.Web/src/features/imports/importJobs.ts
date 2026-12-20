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
    describe: (result) => `${result.acceptedRecords} observations retained / ${result.rejectedRecords} quarantined`,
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

/** dumphfdl, dumpvdl2 and acarsdec share one status line. */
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

/** The upload limit the backend enforces (ImportRules.MaximumUploadBytes). */
export const MAXIMUM_UPLOAD_BYTES = 64 * 1024 * 1024

/** Sends a chosen file as the raw request body, so the backend can stream it line by line. */
function uploadFile(importId: string, file: File): Promise<Response> {
  return fetch(`${apiPath`/api/imports/${importId}/upload`}?fileName=${encodeURIComponent(file.name)}`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/x-ndjson' },
    body: file,
  })
}

/**
 * Runs an import: the bundled sample, or `file` when the operator chose one. Either way the
 * result goes to the job's status line and the affected slices are re-read.
 */
export async function runImport(live: LiveStores, job: ImportJob, file?: File) {
  if (file && file.size > MAXIMUM_UPLOAD_BYTES) {
    setStatus(live, job.statusKey, `${file.name} is larger than the ${MAXIMUM_UPLOAD_BYTES / (1024 * 1024)} MB import limit`)
    return
  }

  setStatus(live, job.statusKey, file ? `${job.pending} from ${file.name}` : job.pending)

  try {
    const response = file ? await uploadFile(job.importId, file) : await send(apiPath`/api/imports/${job.importId}/start`)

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
