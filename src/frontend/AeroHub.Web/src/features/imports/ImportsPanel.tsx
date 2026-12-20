import { useLiveStores } from '../../realtime/LiveStoresContext.ts'
import { useStore } from '../../realtime/store.ts'
import { ExternalDecoderSection } from './ExternalDecoderSection.tsx'
import { ImportFileForm } from './ImportFileForm.tsx'
import { ImportDiagnostics } from './ImportDiagnostics.tsx'
import { externalDecoderImportJob, IMPORT_JOBS, runImport, useImportStatus, type ImportJob } from './importJobs.ts'

function ImportButton({ job, label }: { job: ImportJob; label: string }) {
  const live = useLiveStores()
  return (
    <>
      <button className="action secondary" type="button" onClick={() => runImport(live, job)}>
        {label}
      </button>
      <p className="panel-copy status-line">{useImportStatus(job.statusKey)}</p>
    </>
  )
}

const DUMPHFDL = externalDecoderImportJob('sample-dumphfdl-json', 'dumphfdl')
const DUMPVDL2 = externalDecoderImportJob('sample-dumpvdl2-json', 'dumpvdl2')
const ACARSDEC = externalDecoderImportJob('sample-acarsdec-json', 'acarsdec')

export function ImportsPanel() {
  const live = useLiveStores()
  const imports = useStore(live.catalog).imports
  const diagnostics = useStore(live.importDiagnostics)
  const externalStatus = useImportStatus(DUMPHFDL.statusKey)

  return (
    <article className="panel" id="imports">
      <div className="panel-heading">
        <h2>Imports</h2>
        <span>{diagnostics.length} diagnostics</span>
      </div>
      <p className="panel-copy">
        Native decoder output and imported app output will share the same normalized message and aircraft-track pipeline.
      </p>
      <ImportButton job={IMPORT_JOBS.acars} label="Start NDJSON Import" />
      <ImportButton job={IMPORT_JOBS.adsb} label="Start ADS-B Import" />
      <ImportButton job={IMPORT_JOBS.satcom} label="Start SATCOM Import" />
      <ImportButton job={IMPORT_JOBS.radiosonde} label="Start RadioSonde Import" />
      <div className="split-actions">
        <button className="action secondary" type="button" onClick={() => runImport(live, DUMPHFDL)}>
          Import dumphfdl
        </button>
        <button className="action secondary" type="button" onClick={() => runImport(live, DUMPVDL2)}>
          Import dumpvdl2
        </button>
        <button className="action secondary" type="button" onClick={() => runImport(live, ACARSDEC)}>
          Import acarsdec
        </button>
      </div>
      <p className="panel-copy status-line">{externalStatus}</p>
      <ImportFileForm />
      <ul className="status-list">
        {imports.map((importSource) => (
          <li key={importSource.id}>
            <strong>{importSource.name}</strong>
            <span>{importSource.sourceFormat} / {importSource.state}</span>
            <span>{importSource.acceptedRecords} accepted / {importSource.rejectedRecords} quarantined</span>
            {importSource.lastError ? <span>{importSource.lastError}</span> : null}
          </li>
        ))}
      </ul>
      <ImportDiagnostics diagnostics={diagnostics} />
      <ExternalDecoderSection />
    </article>
  )
}
