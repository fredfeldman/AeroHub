import { formatTime } from '../../lib/format.ts'
import type { Dump1090ConnectionSnapshot, Dump1090FormState, ImportDiagnostic } from '../../types.ts'
import { ImportDiagnostics } from './ImportDiagnostics.tsx'
import './imports.css'

export function Dump1090Panel({
  status,
  diagnostics,
  form,
  actionState,
  onFormChange,
  onConnect,
  onDisconnect,
}: {
  status: Dump1090ConnectionSnapshot | null
  diagnostics: ImportDiagnostic[]
  form: Dump1090FormState
  actionState: string
  onFormChange: (form: Dump1090FormState) => void
  onConnect: () => void
  onDisconnect: () => void
}) {
  const isActive = status?.state === 'Online' || status?.state === 'Starting' || status?.state === 'Degraded'

  return (
    <section className="dump1090-panel" aria-label="Network ADS-B (dump1090) source">
      <div className="panel-heading compact-heading">
        <h2>Network ADS-B (dump1090)</h2>
        <span>{status?.state ?? 'Offline'}</span>
      </div>
      <div className="dump1090-form">
        <label>
          Host
          <input
            type="text"
            value={form.host}
            placeholder="192.168.1.50"
            onChange={(event) => onFormChange({ ...form, host: event.target.value })}
          />
        </label>
        <label>
          Port
          <input
            type="number"
            min={1}
            max={65535}
            value={form.port}
            onChange={(event) => onFormChange({ ...form, port: Number(event.target.value) })}
          />
        </label>
        <label>
          JSON path
          <input
            type="text"
            value={form.jsonPath}
            onChange={(event) => onFormChange({ ...form, jsonPath: event.target.value })}
          />
        </label>
        <label>
          Poll seconds
          <input
            type="number"
            min={1}
            max={3600}
            value={form.pollIntervalSeconds}
            onChange={(event) => onFormChange({ ...form, pollIntervalSeconds: Number(event.target.value) })}
          />
        </label>
      </div>
      <div className="scenario-actions">
        <button className="action compact-action" type="button" onClick={onConnect} disabled={!form.host.trim()}>
          Connect
        </button>
        <button className="action compact-action secondary" type="button" onClick={onDisconnect} disabled={!isActive}>
          Disconnect
        </button>
      </div>
      <p className="panel-copy status-line">{actionState}</p>
      {status ? (
        <dl className="metrics compact">
          <div>
            <dt>Endpoint</dt>
            <dd>{status.host ? `${status.host}:${status.port}${status.jsonPath ?? ''}` : 'n/a'}</dd>
          </div>
          <div>
            <dt>Accepted</dt>
            <dd>{status.acceptedRecords}</dd>
          </div>
          <div>
            <dt>Quarantined</dt>
            <dd>{status.rejectedRecords}</dd>
          </div>
          <div>
            <dt>Last poll</dt>
            <dd>{formatTime(status.lastPolledAtUtc)}</dd>
          </div>
        </dl>
      ) : null}
      {status?.lastError ? <p className="panel-copy status-line">{status.lastError}</p> : null}
      <ImportDiagnostics diagnostics={diagnostics} />
    </section>
  )
}
