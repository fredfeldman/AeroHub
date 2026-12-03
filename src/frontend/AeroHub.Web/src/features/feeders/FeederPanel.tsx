import { useState } from 'react'
import { formatBytes } from '../../lib/format.ts'
import type { FeederDiagnostic, FeederStatus } from '../../types.ts'
import { FeederDiagnostics } from './FeederDiagnostics.tsx'
import './feeders.css'

export type FeederTarget = { host: string; port: number }

const isRunning = (feeder: FeederStatus) => feeder.state === 'Online' || feeder.state === 'Degraded' || feeder.state === 'Starting'

/** One SBS-1 feeder: where it listens or pushes to, its counters, and its controls. */
function FeederCard({
  feeder,
  onStart,
  onStop,
  onSendCurrent,
}: {
  feeder: FeederStatus
  onStart: (id: string, target: FeederTarget) => void
  onStop: (id: string) => void
  onSendCurrent: (id: string) => void
}) {
  const [host, setHost] = useState(feeder.host ?? '127.0.0.1')
  const [port, setPort] = useState(String(feeder.port))
  const running = isRunning(feeder)
  const listens = feeder.mode === 'ServerListener'

  if (feeder.isAvailable === false) {
    return (
      <article className="feeder-unavailable">
        <div>
          <strong>{feeder.name}</strong>
          <span>{feeder.protocol} / not available</span>
          {feeder.unavailableReason ? <small>{feeder.unavailableReason}</small> : null}
        </div>
      </article>
    )
  }

  return (
    <article>
      <div>
        <strong>{feeder.name}</strong>
        <span>{feeder.targetService}</span>
        <span>
          {listens ? 'Listening on' : 'Pushing to'} {feeder.host}:{feeder.port} / <strong>{feeder.state}</strong>
          {listens && running ? ` / ${feeder.connectedClients} reader${feeder.connectedClients === 1 ? '' : 's'}` : ''}
        </span>
        <span>
          Sent {feeder.framesSent.toLocaleString()} lines ({formatBytes(feeder.bytesSent)}) / dropped {feeder.framesDropped.toLocaleString()}
        </span>
        {feeder.lastError ? <small>{feeder.lastError}</small> : null}
      </div>
      <form
        className="feeder-target"
        onSubmit={(event) => {
          event.preventDefault()
          onStart(feeder.id, { host: host.trim(), port: Number(port) })
        }}
      >
        <label>
          <span>{listens ? 'Listen address' : 'Receiver host'}</span>
          <input value={host} onChange={(event) => setHost(event.target.value)} disabled={running} required spellCheck={false} />
        </label>
        <label>
          <span>Port</span>
          <input value={port} onChange={(event) => setPort(event.target.value)} disabled={running} inputMode="numeric" pattern="[0-9]{1,5}" required />
        </label>
        <div className="scenario-actions">
          {running ? (
            <button type="button" onClick={() => onStop(feeder.id)} aria-label={`Stop feeder ${feeder.name}`}>stop</button>
          ) : (
            <button type="submit" aria-label={`Start feeder ${feeder.name}`}>start</button>
          )}
          <button type="button" disabled={!running} onClick={() => onSendCurrent(feeder.id)} aria-label={`Send current aircraft to ${feeder.name}`}>
            send current aircraft
          </button>
        </div>
      </form>
    </article>
  )
}

export function FeederPanel({
  feeders,
  diagnostics,
  actionState,
  onStart,
  onStop,
  onSendCurrent,
}: {
  feeders: FeederStatus[]
  diagnostics: FeederDiagnostic[]
  actionState: string
  onStart: (id: string, target: FeederTarget) => void
  onStop: (id: string) => void
  onSendCurrent: (id: string) => void
}) {
  // Available feeders first; the Beast entries only explain why they can't run.
  const ordered = [...feeders].sort((a, b) => Number(b.isAvailable !== false) - Number(a.isAvailable !== false))

  return (
    <section className="external-panel" aria-label="Aircraft data feeders">
      <div className="panel-heading compact-heading">
        <h2>Data Feeders (SBS-1)</h2>
        <span>{feeders.filter((f) => f.state === 'Online').length} active</span>
      </div>
      <p className="panel-copy">Shares live aircraft as BaseStation (SBS-1) lines, the format dump1090 serves on port 30003.</p>
      <p className="panel-copy status-line">{actionState}</p>
      <div className="process-list">
        {ordered.map((feeder) => (
          <FeederCard key={feeder.id} feeder={feeder} onStart={onStart} onStop={onStop} onSendCurrent={onSendCurrent} />
        ))}
      </div>
      <FeederDiagnostics diagnostics={diagnostics} />
    </section>
  )
}
