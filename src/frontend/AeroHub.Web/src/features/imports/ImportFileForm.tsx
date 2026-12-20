import { useRef, useState } from 'react'
import { useLiveStores } from '../../realtime/LiveStoresContext.ts'
import { externalDecoderImportJob, IMPORT_JOBS, runImport, useImportStatus, type ImportJob } from './importJobs.ts'

/** Each import type a file can be fed through, reporting to one shared "upload" status line. */
const UPLOAD_TARGETS: Array<{ label: string; job: ImportJob }> = [
  { label: 'ACARS NDJSON', job: IMPORT_JOBS.acars },
  { label: 'ADS-B readsb JSON', job: IMPORT_JOBS.adsb },
  { label: 'Remote ID JSON', job: IMPORT_JOBS.remoteId },
  { label: 'SATCOM Aero JSON', job: IMPORT_JOBS.satcom },
  { label: 'RadioSonde JSON', job: IMPORT_JOBS.radiosonde },
  { label: 'dumphfdl JSON', job: externalDecoderImportJob('sample-dumphfdl-json', 'dumphfdl') },
  { label: 'dumpvdl2 JSON', job: externalDecoderImportJob('sample-dumpvdl2-json', 'dumpvdl2') },
  { label: 'acarsdec JSON', job: externalDecoderImportJob('sample-acarsdec-json', 'acarsdec') },
].map((target) => ({ ...target, job: { ...target.job, statusKey: 'upload' } }))

/** Picks an import type and a local NDJSON file, then streams the file through that import. */
export function ImportFileForm() {
  const live = useLiveStores()
  const [targetIndex, setTargetIndex] = useState(0)
  const fileInput = useRef<HTMLInputElement>(null)
  const status = useImportStatus('upload')

  function importChosenFile() {
    const input = fileInput.current
    const file = input?.files?.[0]

    if (!input || !file) {
      return
    }

    // Clear the input so choosing the same file again still fires a change.
    input.value = ''
    void runImport(live, UPLOAD_TARGETS[targetIndex].job, file)
  }

  return (
    <div className="import-file-form">
      <label className="filter">
        <span>Import a file as</span>
        <select value={targetIndex} onChange={(event) => setTargetIndex(Number(event.target.value))}>
          {UPLOAD_TARGETS.map((target, index) => (
            <option key={target.label} value={index}>
              {target.label}
            </option>
          ))}
        </select>
      </label>
      <input ref={fileInput} type="file" accept=".ndjson,.jsonl,.json,.txt" hidden onChange={importChosenFile} />
      <button className="action secondary" type="button" onClick={() => fileInput.current?.click()}>
        Choose file…
      </button>
      <p className="panel-copy status-line">{status === 'Idle' ? 'One JSON record per line, up to 64 MB.' : status}</p>
    </div>
  )
}
