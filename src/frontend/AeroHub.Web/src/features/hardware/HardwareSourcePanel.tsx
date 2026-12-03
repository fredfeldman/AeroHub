import { formatHz } from '../../lib/format.ts'
import type { HardwareSource, HardwareSourceDiagnostic } from '../../types.ts'
import { HardwareDiagnostics } from './HardwareDiagnostics.tsx'
import './hardware.css'

export function HardwareSourcePanel({
  sources,
  diagnostics,
  actionState,
  onStart,
  onStop,
  onSimulate,
}: {
  sources: HardwareSource[]
  diagnostics: HardwareSourceDiagnostic[]
  actionState: string
  onStart: (source: HardwareSource) => void
  onStop: (sourceId: string) => void
  onSimulate: (sourceId: string, scenario: string) => void
}) {
  return (
    <section className="hardware-panel" aria-label="Hardware source adapters">
      <div className="panel-heading compact-heading">
        <h2>Source Adapters</h2>
        <span>{diagnostics.length} diagnostics</span>
      </div>
      <p className="panel-copy status-line">{actionState}</p>
      <div className="hardware-source-list">
        {sources.map((source) => (
          <article key={source.id}>
            <div className="hardware-source-header">
              <div>
                <strong>{source.name}</strong>
                <span>{source.adapterName} / {source.inputKind} / {source.state}</span>
              </div>
              <span>{source.ownerDecoderId ?? 'unowned'}</span>
            </div>
            <dl className="metrics compact hardware-metrics">
              <div>
                <dt>Sample rate</dt>
                <dd>{formatHz(source.metrics.configuredSampleRateHz)}</dd>
              </div>
              <div>
                <dt>Bandwidth</dt>
                <dd>{formatHz(source.metrics.configuredBandwidthHz)}</dd>
              </div>
              <div>
                <dt>Queue</dt>
                <dd>{source.metrics.queueDepth}</dd>
              </div>
              <div>
                <dt>Drops</dt>
                <dd>{source.metrics.droppedBuffers}</dd>
              </div>
              <div>
                <dt>Reconnects</dt>
                <dd>{source.metrics.reconnectCount}</dd>
              </div>
              <div>
                <dt>SNR</dt>
                <dd>{source.metrics.snrDb?.toFixed(1) ?? 'n/a'} dB</dd>
              </div>
            </dl>
            <p className="source-capabilities">
              {formatHz(source.capabilities.minimumSampleRateHz)}-{formatHz(source.capabilities.maximumSampleRateHz)} / {source.capabilities.streamFraming} / {source.capabilities.acknowledgesTuneCommands ? 'acknowledged control' : 'fire-and-forget control'}
            </p>
            {source.lastError ? <p className="panel-copy status-line">{source.lastError}</p> : null}
            <div className="scenario-actions hardware-actions">
              <button type="button" onClick={() => onStart(source)} aria-label={`Start ${source.name}`}>start</button>
              <button type="button" onClick={() => onStop(source.id)} aria-label={`Stop ${source.name}`}>stop</button>
              {['buffer-drop', 'reconnect', 'clipping', 'failure'].map((scenario) => (
                <button key={scenario} type="button" onClick={() => onSimulate(source.id, scenario)} aria-label={`Simulate ${scenario} for ${source.name}`}>
                  {scenario}
                </button>
              ))}
            </div>
          </article>
        ))}
      </div>
      <HardwareDiagnostics diagnostics={diagnostics} />
    </section>
  )
}
