import { formatBytes } from '../../lib/format.ts'
import type { FeederDiagnostic, FeederStatus } from '../../types.ts'
import { FeederDiagnostics } from './FeederDiagnostics.tsx'

export function FeederPanel({
  feeders,
  diagnostics,
  actionState,
  onStart,
  onStop,
  onTest,
}: {
  feeders: FeederStatus[]
  diagnostics: FeederDiagnostic[]
  actionState: string
  onStart: (id: string) => void
  onStop: (id: string) => void
  onTest: (id: string) => void
}) {
  return (
    <section className="external-panel" aria-label="Flight tracking online data feeders">
      <div className="panel-heading compact-heading">
        <h2>Data Feeders (FlightAware)</h2>
        <span>{feeders.filter((f) => f.state === 'Online').length} active</span>
      </div>
      <p className="panel-copy status-line">{actionState}</p>
      <div className="process-list">
        {feeders.map((feeder) => (
          <article key={feeder.id}>
            <div>
              <strong>{feeder.name}</strong>
              <span>Target: <strong>{feeder.targetService}</strong> ({feeder.host}:{feeder.port})</span>
              <span>Protocol: {feeder.protocol} / Mode: {feeder.mode} / State: <strong>{feeder.state}</strong></span>
              <span>Sent: {feeder.framesSent} frames ({formatBytes(feeder.bytesSent)}) | Clients: {feeder.connectedClients}</span>
              {feeder.lastError ? <small>{feeder.lastError}</small> : null}
            </div>
            <div className="scenario-actions">
              <button type="button" onClick={() => onStart(feeder.id)} aria-label={`Start feeder ${feeder.name}`}>start</button>
              <button type="button" onClick={() => onStop(feeder.id)} aria-label={`Stop feeder ${feeder.name}`}>stop</button>
              <button type="button" onClick={() => onTest(feeder.id)} aria-label={`Send test frame for ${feeder.name}`}>test-frame</button>
            </div>
          </article>
        ))}
      </div>
      <FeederDiagnostics diagnostics={diagnostics} />
    </section>
  )
}
